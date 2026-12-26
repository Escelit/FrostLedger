//! # BreachOracle
//!
//! The authoritative on-chain record of confirmed cold chain violations.
//!
//! The .NET AnomalyDetector service writes here when it has confirmed that a
//! sensor reading or reading pattern constitutes a genuine excursion. The
//! InsuranceVault reads from this contract to determine whether a parametric
//! payout should trigger.
//!
//! ## Dispute window
//!
//! After a breach is reported, there is a configurable `dispute_window_seconds`
//! (default: 86400 = 24 hours) during which the custodian may challenge the
//! breach by submitting counter-evidence. The admin (a multi-sig or DAO in
//! production) resolves disputes. Until resolved, the InsuranceVault cannot
//! finalise a payout for a disputed breach.
//!
//! ## Breach types
//!
//! | Type | Description |
//! |------|-------------|
//! | `TemperatureExcursion` | Reading outside allowed min/max range |
//! | `HumidityExcursion` | Humidity above allowed maximum |
//! | `ShockEvent` | Accelerometer detected impact above threshold |
//! | `CustodyGap` | No readings for > N minutes during a custody leg |
//! | `SensorTamper` | Statistical signature of sensor manipulation |
//! | `MktExceeded` | Cumulative MKT exceeded product limit |

#![no_std]

use soroban_sdk::{
    contract, contractclient, contractimpl, contracttype, symbol_short, Address, Bytes, BytesN,
    Env, Symbol, Vec,
};

// ── Cross-contract interface to ShipmentRegistry ─────────────────────────────

#[contractclient(name = "ShipmentRegistryClient")]
pub trait ShipmentRegistryInterface {
    fn record_breach(env: Env, shipment_id: BytesN<32>);
}

// ── Cross-contract interface to Noir / RISC Zero ZK Verifier ──────────────────

#[contractclient(name = "ZkVerifierClient")]
pub trait ZkVerifierInterface {
    fn verify_proof(env: Env, proof: Bytes, public_inputs: Bytes) -> bool;
}

// ── TTL constants ─────────────────────────────────────────────────────────────

const TTL_THRESHOLD: u32 = 100_000;
const TTL_EXTEND_TO: u32 = 518_400;

// ── Storage keys ─────────────────────────────────────────────────────────────

#[contracttype]
#[derive(Clone)]
pub enum DataKey {
    Admin,
    ShipmentRegistry,
    ZkVerifier,
    Paused,
    DisputeWindowSeconds,
    Breach(BytesN<32>),
    ShipmentBreaches(BytesN<32>),
    Dispute(BytesN<32>),
}

// ── Types ─────────────────────────────────────────────────────────────────────

#[contracttype]
#[derive(Clone, PartialEq, Eq, Debug)]
pub enum BreachType {
    TemperatureExcursion,
    HumidityExcursion,
    ShockEvent,
    CustodyGap,
    SensorTamper,
    MktExceeded,
}

#[contracttype]
#[derive(Clone, PartialEq, Eq, Debug)]
pub enum BreachStatus {
    /// Reported, within dispute window.
    Reported,
    /// Dispute filed by custodian.
    Disputed,
    /// Dispute resolved — breach confirmed.
    Confirmed,
    /// Dispute resolved — breach overturned.
    Overturned,
}

#[contracttype]
#[derive(Clone, Debug)]
pub struct BreachRecord {
    pub breach_id: BytesN<32>,
    pub shipment_id: BytesN<32>,
    /// The CustodyLedger leg_id during which the breach occurred.
    pub leg_id: BytesN<32>,
    pub breach_type: BreachType,
    /// How long the excursion lasted, in seconds.
    pub duration_seconds: u32,
    /// Maximum deviation from allowed range, in tenths of a degree (or percent for humidity).
    pub max_deviation: i32,
    /// SHA-256 of the off-chain evidence package (batch IDs, raw readings, ML report).
    pub evidence_hash: BytesN<32>,
    /// Ledger timestamp when this breach was reported.
    pub reported_at: u64,
    pub status: BreachStatus,
}

#[contracttype]
#[derive(Clone, Debug)]
pub struct Dispute {
    pub dispute_id: BytesN<32>,
    pub breach_id: BytesN<32>,
    /// Party filing the dispute (must be the leg custodian).
    pub filed_by: Address,
    /// SHA-256 of counter-evidence package.
    pub counter_evidence_hash: BytesN<32>,
    pub filed_at: u64,
    pub resolved: bool,
    pub outcome_confirmed: bool,
}

// ── Events ────────────────────────────────────────────────────────────────────

const EVT_BREACH: Symbol = symbol_short!("BREACH");
const EVT_DISPUTE: Symbol = symbol_short!("DISPUTE");
const EVT_RESOLVED: Symbol = symbol_short!("RESOLVED");

// ── Contract ──────────────────────────────────────────────────────────────────

#[contract]
pub struct BreachOracle;

#[contractimpl]
impl BreachOracle {
    pub fn init(env: Env, admin: Address, dispute_window_seconds: u32) {
        if env.storage().persistent().has(&DataKey::Admin) {
            panic!("already initialised");
        }
        env.storage().persistent().set(&DataKey::Admin, &admin);
        env.storage().persistent().extend_ttl(&DataKey::Admin, TTL_THRESHOLD, TTL_EXTEND_TO);
        env.storage()
            .persistent()
            .set(&DataKey::DisputeWindowSeconds, &dispute_window_seconds);
        env.storage().persistent().extend_ttl(&DataKey::DisputeWindowSeconds, TTL_THRESHOLD, TTL_EXTEND_TO);
    }

    /// Link the ShipmentRegistry contract so confirmed/reported breaches
    /// automatically update shipment state on-chain.
    pub fn set_shipment_registry(env: Env, shipment_registry: Address) {
        Self::require_admin(&env);
        env.storage()
            .persistent()
            .set(&DataKey::ShipmentRegistry, &shipment_registry);
        env.storage()
            .persistent()
            .extend_ttl(&DataKey::ShipmentRegistry, TTL_THRESHOLD, TTL_EXTEND_TO);
    }

    /// Configure the trusted Noir / RISC Zero ZK verifier contract.
    pub fn set_zk_verifier(env: Env, verifier: Address) {
        Self::require_admin(&env);
        env.storage()
            .persistent()
            .set(&DataKey::ZkVerifier, &verifier);
        env.storage()
            .persistent()
            .extend_ttl(&DataKey::ZkVerifier, TTL_THRESHOLD, TTL_EXTEND_TO);
    }

    /// Pause or unpause breach reporting and disputing.
    pub fn set_paused(env: Env, paused: bool) {
        Self::require_admin(&env);
        env.storage().persistent().set(&DataKey::Paused, &paused);
        env.storage()
            .persistent()
            .extend_ttl(&DataKey::Paused, TTL_THRESHOLD, TTL_EXTEND_TO);
    }

    pub fn is_paused(env: Env) -> bool {
        env.storage()
            .persistent()
            .get(&DataKey::Paused)
            .unwrap_or(false)
    }

    /// Report a confirmed breach. Only admin (backend oracle) may call this.
    pub fn report_breach(
        env: Env,
        breach_id: BytesN<32>,
        shipment_id: BytesN<32>,
        leg_id: BytesN<32>,
        breach_type: BreachType,
        duration_seconds: u32,
        max_deviation: i32,
        evidence_hash: BytesN<32>,
    ) -> BreachRecord {
        Self::require_admin(&env);
        Self::report_breach_internal(
            &env,
            breach_id,
            shipment_id,
            leg_id,
            breach_type,
            duration_seconds,
            max_deviation,
            evidence_hash,
            BreachStatus::Reported,
        )
    }

    /// Permissionlessly report a breach backed by a ZK proof (Noir / RISC Zero).
    ///
    /// Because the proof is verified on-chain by the configured `ZkVerifier`,
    /// the breach is recorded directly as `Confirmed` without trusting an admin.
    pub fn report_breach_with_proof(
        env: Env,
        breach_id: BytesN<32>,
        shipment_id: BytesN<32>,
        leg_id: BytesN<32>,
        breach_type: BreachType,
        duration_seconds: u32,
        max_deviation: i32,
        evidence_hash: BytesN<32>,
        proof: Bytes,
        public_inputs: Bytes,
    ) -> BreachRecord {
        let verifier: Address = env
            .storage()
            .persistent()
            .get(&DataKey::ZkVerifier)
            .expect("zk verifier not configured");
        let zk_client = ZkVerifierClient::new(&env, &verifier);
        if !zk_client.verify_proof(&proof, &public_inputs) {
            panic!("invalid zk proof");
        }

        Self::report_breach_internal(
            &env,
            breach_id,
            shipment_id,
            leg_id,
            breach_type,
            duration_seconds,
            max_deviation,
            evidence_hash,
            BreachStatus::Confirmed,
        )
    }

    /// File a dispute against a reported breach.
    /// Must be called within the dispute window.
    pub fn dispute_breach(
        env: Env,
        dispute_id: BytesN<32>,
        breach_id: BytesN<32>,
        filed_by: Address,
        counter_evidence_hash: BytesN<32>,
    ) -> Dispute {
        Self::require_not_paused(&env);
        filed_by.require_auth();

        let mut record = Self::get_breach_internal(&env, &breach_id);

        if record.status != BreachStatus::Reported {
            panic!("breach is not in Reported status");
        }

        let window: u32 = env
            .storage()
            .persistent()
            .get(&DataKey::DisputeWindowSeconds)
            .unwrap_or(86400);

        let now = env.ledger().timestamp();
        if now > record.reported_at + window as u64 {
            panic!("dispute window has closed");
        }

        record.status = BreachStatus::Disputed;
        env.storage()
            .persistent()
            .set(&DataKey::Breach(breach_id.clone()), &record);

        let dispute = Dispute {
            dispute_id: dispute_id.clone(),
            breach_id: breach_id.clone(),
            filed_by,
            counter_evidence_hash,
            filed_at: now,
            resolved: false,
            outcome_confirmed: false,
        };

        env.storage()
            .persistent()
            .set(&DataKey::Dispute(dispute_id.clone()), &dispute);
        env.events()
            .publish((EVT_DISPUTE, dispute_id), dispute.clone());
        dispute
    }

    /// Resolve a dispute. Only admin may call this.
    /// `confirm_breach`: true = breach stands, false = breach overturned.
    pub fn resolve_dispute(env: Env, dispute_id: BytesN<32>, confirm_breach: bool) -> Dispute {
        Self::require_admin(&env);

        let mut dispute: Dispute = env
            .storage()
            .persistent()
            .get(&DataKey::Dispute(dispute_id.clone()))
            .expect("dispute not found");

        if dispute.resolved {
            panic!("dispute already resolved");
        }

        dispute.resolved = true;
        dispute.outcome_confirmed = confirm_breach;

        let mut record = Self::get_breach_internal(&env, &dispute.breach_id);
        record.status = if confirm_breach {
            BreachStatus::Confirmed
        } else {
            BreachStatus::Overturned
        };

        env.storage()
            .persistent()
            .set(&DataKey::Breach(dispute.breach_id.clone()), &record);
        env.storage()
            .persistent()
            .set(&DataKey::Dispute(dispute_id.clone()), &dispute);

        env.events()
            .publish((EVT_RESOLVED, dispute_id), confirm_breach);
        dispute
    }

    // ── Queries ───────────────────────────────────────────────────────────────

    pub fn get_breach(env: Env, breach_id: BytesN<32>) -> BreachRecord {
        Self::get_breach_internal(&env, &breach_id)
    }

    pub fn get_shipment_breaches(env: Env, shipment_id: BytesN<32>) -> Vec<BytesN<32>> {
        env.storage()
            .persistent()
            .get(&DataKey::ShipmentBreaches(shipment_id))
            .unwrap_or(Vec::new(&env))
    }

    pub fn is_breach_actionable(env: Env, breach_id: BytesN<32>) -> bool {
        let record = Self::get_breach_internal(&env, &breach_id);
        let window: u32 = env
            .storage()
            .persistent()
            .get(&DataKey::DisputeWindowSeconds)
            .unwrap_or(86400);
        let now = env.ledger().timestamp();
        match record.status {
            BreachStatus::Confirmed => true,
            BreachStatus::Reported => now > record.reported_at + window as u64,
            _ => false,
        }
    }

    // ── Internal ──────────────────────────────────────────────────────────────

    fn require_admin(env: &Env) {
        let admin: Address = env
            .storage()
            .persistent()
            .get(&DataKey::Admin)
            .expect("not initialised");
        admin.require_auth();
        env.storage().persistent().extend_ttl(&DataKey::Admin, TTL_THRESHOLD, TTL_EXTEND_TO);
    }

    fn require_not_paused(env: &Env) {
        if Self::is_paused(env.clone()) {
            panic!("contract is paused");
        }
    }

    fn report_breach_internal(
        env: &Env,
        breach_id: BytesN<32>,
        shipment_id: BytesN<32>,
        leg_id: BytesN<32>,
        breach_type: BreachType,
        duration_seconds: u32,
        max_deviation: i32,
        evidence_hash: BytesN<32>,
        status: BreachStatus,
    ) -> BreachRecord {
        Self::require_not_paused(env);

        if env
            .storage()
            .persistent()
            .has(&DataKey::Breach(breach_id.clone()))
        {
            panic!("breach_id already exists");
        }

        let record = BreachRecord {
            breach_id: breach_id.clone(),
            shipment_id: shipment_id.clone(),
            leg_id,
            breach_type,
            duration_seconds,
            max_deviation,
            evidence_hash,
            reported_at: env.ledger().timestamp(),
            status,
        };

        let b_key = DataKey::Breach(breach_id.clone());
        env.storage().persistent().set(&b_key, &record);
        env.storage().persistent().extend_ttl(&b_key, TTL_THRESHOLD, TTL_EXTEND_TO);

        let s_key = DataKey::ShipmentBreaches(shipment_id.clone());
        let mut list: Vec<BytesN<32>> = env
            .storage()
            .persistent()
            .get(&s_key)
            .unwrap_or(Vec::new(env));
        list.push_back(breach_id.clone());
        env.storage().persistent().set(&s_key, &list);
        env.storage().persistent().extend_ttl(&s_key, TTL_THRESHOLD, TTL_EXTEND_TO);

        if let Some(registry) = env
            .storage()
            .persistent()
            .get::<DataKey, Address>(&DataKey::ShipmentRegistry)
        {
            let client = ShipmentRegistryClient::new(env, &registry);
            client.record_breach(&shipment_id);
        }

        env.events()
            .publish((EVT_BREACH, breach_id), record.clone());
        record
    }

    fn get_breach_internal(env: &Env, breach_id: &BytesN<32>) -> BreachRecord {
        env.storage()
            .persistent()
            .get(&DataKey::Breach(breach_id.clone()))
            .expect("breach not found")
    }
}

// ── Tests ─────────────────────────────────────────────────────────────────────

#[cfg(test)]
mod tests {
    use super::*;
    use soroban_sdk::{testutils::Address as _, Address, BytesN, Env};

    fn id(env: &Env, seed: u8) -> BytesN<32> {
        BytesN::from_array(env, &[seed; 32])
    }

    #[test]
    fn test_report_and_retrieve() {
        let env = Env::default();
        env.mock_all_auths();

        let cid = env.register_contract(None, BreachOracle);
        let client = BreachOracleClient::new(&env, &cid);
        let admin = Address::generate(&env);
        client.init(&admin, &86400u32);

        let breach = client.report_breach(
            &id(&env, 1),
            &id(&env, 2),
            &id(&env, 3),
            &BreachType::TemperatureExcursion,
            &3600u32,
            &30i32,
            &id(&env, 4),
        );

        assert_eq!(breach.status, BreachStatus::Reported);
        assert_eq!(breach.duration_seconds, 3600);
    }

    #[test]
    fn test_dispute_and_resolve() {
        let env = Env::default();
        env.mock_all_auths();

        let cid = env.register_contract(None, BreachOracle);
        let client = BreachOracleClient::new(&env, &cid);
        let admin = Address::generate(&env);
        client.init(&admin, &86400u32);

        client.report_breach(
            &id(&env, 10),
            &id(&env, 11),
            &id(&env, 12),
            &BreachType::HumidityExcursion,
            &1800u32,
            &50i32,
            &id(&env, 13),
        );

        let custodian = Address::generate(&env);
        client.dispute_breach(&id(&env, 20), &id(&env, 10), &custodian, &id(&env, 21));

        let record = client.get_breach(&id(&env, 10));
        assert_eq!(record.status, BreachStatus::Disputed);

        client.resolve_dispute(&id(&env, 20), &true);
        let final_record = client.get_breach(&id(&env, 10));
        assert_eq!(final_record.status, BreachStatus::Confirmed);
    }

    #[contract]
    pub struct MockZkVerifier;

    #[contractimpl]
    impl MockZkVerifier {
        pub fn verify_proof(_env: Env, proof: Bytes, _public_inputs: Bytes) -> bool {
            proof.len() > 0 && proof.get(0) == Some(1)
        }
    }

    #[test]
    fn test_zk_proof_breach_confirmed_permissionlessly() {
        let env = Env::default();
        env.mock_all_auths();

        let verifier_id = env.register(MockZkVerifier, ());
        let cid = env.register(BreachOracle, ());
        let client = BreachOracleClient::new(&env, &cid);
        let admin = Address::generate(&env);
        client.init(&admin, &86400u32);
        client.set_zk_verifier(&verifier_id);

        let valid_proof = Bytes::from_slice(&env, &[1, 2, 3, 4]);
        let pub_inputs = Bytes::from_slice(&env, &[42]);

        let breach = client.report_breach_with_proof(
            &id(&env, 50),
            &id(&env, 51),
            &id(&env, 52),
            &BreachType::MktExceeded,
            &1200u32,
            &25i32,
            &id(&env, 53),
            &valid_proof,
            &pub_inputs,
        );

        assert_eq!(breach.status, BreachStatus::Confirmed);
        assert!(client.is_breach_actionable(&id(&env, 50)));
    }

    #[test]
    #[should_panic(expected = "invalid zk proof")]
    fn test_zk_proof_breach_rejects_invalid_proof() {
        let env = Env::default();
        env.mock_all_auths();

        let verifier_id = env.register(MockZkVerifier, ());
        let cid = env.register(BreachOracle, ());
        let client = BreachOracleClient::new(&env, &cid);
        let admin = Address::generate(&env);
        client.init(&admin, &86400u32);
        client.set_zk_verifier(&verifier_id);

        let bad_proof = Bytes::from_slice(&env, &[0, 2, 3]);
        let pub_inputs = Bytes::from_slice(&env, &[42]);

        client.report_breach_with_proof(
            &id(&env, 60),
            &id(&env, 61),
            &id(&env, 62),
            &BreachType::MktExceeded,
            &1200u32,
            &25i32,
            &id(&env, 63),
            &bad_proof,
            &pub_inputs,
        );
    }
}
