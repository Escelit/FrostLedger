//! # CustodyLedger
//!
//! Records every custody handoff between parties in a shipment's journey.
//!
//! When a party (manufacturer, 3PL, distributor, pharmacy) hands off a
//! shipment, **both** parties must sign: the outgoing party commits the
//! condition root (Merkle root of all readings they collected) and the
//! incoming party accepts. This two-step design prevents either party from
//! unilaterally altering the custody record.
//!
//! ## Handoff state machine
//!
//! ```text
//! initiate_handoff(from, to, condition_root)   → Pending
//! accept_handoff(handoff_id)  [called by `to`] → Accepted
//! reject_handoff(handoff_id)  [called by `to`] → Rejected (shipment stays with `from`)
//! ```
//!
//! ## Gap detection
//!
//! The backend monitors handoff timestamps. If `accept_handoff` is never
//! called within `MAX_PENDING_SECONDS` (configurable, default 3600), the
//! backend can call `expire_handoff` which flags a custody gap — a potential
//! unmonitored interval that the BreachOracle will evaluate.

#![no_std]

use soroban_sdk::{
    contract, contractclient, contractimpl, contracttype, symbol_short, Address, BytesN, Env,
    Symbol, Vec,
};

// ── Cross-contract interface to ShipmentRegistry ─────────────────────────────

#[contracttype]
#[derive(Clone, PartialEq, Eq, Debug)]
pub enum RegistryShipmentStatus {
    Registered,
    InTransit,
    Delivered,
    Breached,
    Recalled,
}

#[contracttype]
#[derive(Clone, Debug)]
pub struct RegistryShipmentState {
    pub shipment_id: BytesN<32>,
    pub manufacturer: Address,
    pub product_hash: BytesN<32>,
    pub temp_min_decidegrees: i32,
    pub temp_max_decidegrees: i32,
    pub humidity_max_decidegrees: u32,
    pub created_at: u64,
    pub status: RegistryShipmentStatus,
    pub breach_count: u32,
    pub current_custodian: Address,
}

#[contractclient(name = "ShipmentRegistryClient")]
pub trait ShipmentRegistryInterface {
    fn get_shipment(env: Env, shipment_id: BytesN<32>) -> RegistryShipmentState;
    fn update_custodian(
        env: Env,
        shipment_id: BytesN<32>,
        new_custodian: Address,
        new_status: RegistryShipmentStatus,
    );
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
    Paused,
    Delegate(Address, Address), // (principal, delegate) -> expires_at
    Handoff(BytesN<32>),
    ShipmentHandoffs(BytesN<32>),
    HandoffCounter,
}

// ── Types ─────────────────────────────────────────────────────────────────────

#[contracttype]
#[derive(Clone, PartialEq, Eq, Debug)]
pub enum HandoffStatus {
    Pending,
    Accepted,
    Rejected,
    Expired,
}

#[contracttype]
#[derive(Clone, Debug)]
pub struct Handoff {
    pub handoff_id: BytesN<32>,
    pub shipment_id: BytesN<32>,
    /// Party relinquishing custody.
    pub from: Address,
    /// Party accepting custody.
    pub to: Address,
    /// Merkle root of all sensor readings collected during this custody leg.
    pub condition_root: BytesN<32>,
    /// Ledger timestamp when the handoff was initiated.
    pub initiated_at: u64,
    /// Ledger timestamp when the handoff was accepted/rejected/expired.
    pub resolved_at: Option<u64>,
    pub status: HandoffStatus,
}

// ── Events ────────────────────────────────────────────────────────────────────

const EVT_INITIATED: Symbol = symbol_short!("INITIATED");
const EVT_ACCEPTED: Symbol = symbol_short!("ACCEPTED");
const EVT_REJECTED: Symbol = symbol_short!("REJECTED");
const EVT_EXPIRED: Symbol = symbol_short!("EXPIRED");

// ── Contract ──────────────────────────────────────────────────────────────────

#[contract]
pub struct CustodyLedger;

#[contractimpl]
impl CustodyLedger {
    pub fn init(env: Env, admin: Address) {
        if env.storage().persistent().has(&DataKey::Admin) {
            panic!("already initialised");
        }
        env.storage().persistent().set(&DataKey::Admin, &admin);
        env.storage().persistent().extend_ttl(&DataKey::Admin, TTL_THRESHOLD, TTL_EXTEND_TO);
        env.storage()
            .persistent()
            .set(&DataKey::HandoffCounter, &0u64);
        env.storage().persistent().extend_ttl(&DataKey::HandoffCounter, TTL_THRESHOLD, TTL_EXTEND_TO);
    }

    /// Link the ShipmentRegistry contract for custodian validation and updates.
    pub fn set_shipment_registry(env: Env, shipment_registry: Address) {
        Self::require_admin(&env);
        env.storage()
            .persistent()
            .set(&DataKey::ShipmentRegistry, &shipment_registry);
        env.storage()
            .persistent()
            .extend_ttl(&DataKey::ShipmentRegistry, TTL_THRESHOLD, TTL_EXTEND_TO);
    }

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

    /// Delegate handoff acceptance authority (e.g. to a 3PL handheld scanner
    /// smart-account session key) until `expires_at`.
    pub fn grant_delegate(env: Env, principal: Address, delegate: Address, expires_at: u64) {
        principal.require_auth();
        let key = DataKey::Delegate(principal, delegate);
        env.storage().persistent().set(&key, &expires_at);
        env.storage().persistent().extend_ttl(&key, TTL_THRESHOLD, TTL_EXTEND_TO);
    }

    pub fn revoke_delegate(env: Env, principal: Address, delegate: Address) {
        principal.require_auth();
        env.storage().persistent().remove(&DataKey::Delegate(principal, delegate));
    }

    /// Initiate a custody handoff.
    ///
    /// `from` must authenticate. `condition_root` is the Merkle root of all
    /// sensor readings collected by `from` during their custody leg.
    /// `handoff_id` should be deterministic: `sha256(shipment_id || from || to || initiated_at)`.
    pub fn initiate_handoff(
        env: Env,
        handoff_id: BytesN<32>,
        shipment_id: BytesN<32>,
        from: Address,
        to: Address,
        condition_root: BytesN<32>,
    ) -> Handoff {
        Self::require_not_paused(&env);
        from.require_auth();

        if env
            .storage()
            .persistent()
            .has(&DataKey::Handoff(handoff_id.clone()))
        {
            panic!("handoff_id already exists");
        }

        if let Some(registry) = env
            .storage()
            .persistent()
            .get::<DataKey, Address>(&DataKey::ShipmentRegistry)
        {
            let client = ShipmentRegistryClient::new(&env, &registry);
            let shipment = client.get_shipment(&shipment_id);
            if shipment.current_custodian != from {
                panic!("from is not the current custodian");
            }
        }

        let handoff = Handoff {
            handoff_id: handoff_id.clone(),
            shipment_id: shipment_id.clone(),
            from,
            to,
            condition_root,
            initiated_at: env.ledger().timestamp(),
            resolved_at: None,
            status: HandoffStatus::Pending,
        };

        let h_key = DataKey::Handoff(handoff_id.clone());
        env.storage().persistent().set(&h_key, &handoff);
        env.storage().persistent().extend_ttl(&h_key, TTL_THRESHOLD, TTL_EXTEND_TO);

        // Append to per-shipment index
        let s_key = DataKey::ShipmentHandoffs(shipment_id);
        let mut list: Vec<BytesN<32>> = env
            .storage()
            .persistent()
            .get(&s_key)
            .unwrap_or(Vec::new(&env));
        list.push_back(handoff_id.clone());
        env.storage().persistent().set(&s_key, &list);
        env.storage().persistent().extend_ttl(&s_key, TTL_THRESHOLD, TTL_EXTEND_TO);

        let count: u64 = env
            .storage()
            .persistent()
            .get(&DataKey::HandoffCounter)
            .unwrap_or(0);
        env.storage()
            .persistent()
            .set(&DataKey::HandoffCounter, &(count + 1));
        env.storage().persistent().extend_ttl(&DataKey::HandoffCounter, TTL_THRESHOLD, TTL_EXTEND_TO);

        env.events()
            .publish((EVT_INITIATED, handoff_id), handoff.clone());
        handoff
    }

    /// Accept a pending handoff. Must be called by the `to` party.
    pub fn accept_handoff(env: Env, handoff_id: BytesN<32>) -> Handoff {
        Self::require_not_paused(&env);
        let handoff = Self::get_handoff_internal(&env, &handoff_id);
        handoff.to.require_auth();
        Self::accept_handoff_internal(&env, handoff)
    }

    /// Accept a pending handoff using a delegated 3PL scanner / session key.
    pub fn accept_handoff_as_delegate(
        env: Env,
        handoff_id: BytesN<32>,
        delegate: Address,
    ) -> Handoff {
        Self::require_not_paused(&env);
        delegate.require_auth();
        let handoff = Self::get_handoff_internal(&env, &handoff_id);
        let expires_at: u64 = env
            .storage()
            .persistent()
            .get(&DataKey::Delegate(handoff.to.clone(), delegate))
            .expect("delegate not authorized");
        if env.ledger().timestamp() > expires_at {
            panic!("delegate session expired");
        }
        Self::accept_handoff_internal(&env, handoff)
    }

    /// Reject a pending handoff. Must be called by the `to` party.
    /// Custody remains with `from`.
    pub fn reject_handoff(env: Env, handoff_id: BytesN<32>) -> Handoff {
        let mut handoff = Self::get_handoff_internal(&env, &handoff_id);
        handoff.to.require_auth();

        if handoff.status != HandoffStatus::Pending {
            panic!("handoff is not pending");
        }

        handoff.status = HandoffStatus::Rejected;
        handoff.resolved_at = Some(env.ledger().timestamp());

        env.storage()
            .persistent()
            .set(&DataKey::Handoff(handoff_id.clone()), &handoff);
        env.events()
            .publish((EVT_REJECTED, handoff_id), handoff.clone());
        handoff
    }

    /// Expire a handoff that was never accepted. Called by admin (backend).
    pub fn expire_handoff(env: Env, handoff_id: BytesN<32>) -> Handoff {
        Self::require_admin(&env);
        let mut handoff = Self::get_handoff_internal(&env, &handoff_id);

        if handoff.status != HandoffStatus::Pending {
            panic!("handoff is not pending");
        }

        handoff.status = HandoffStatus::Expired;
        handoff.resolved_at = Some(env.ledger().timestamp());

        env.storage()
            .persistent()
            .set(&DataKey::Handoff(handoff_id.clone()), &handoff);
        env.events()
            .publish((EVT_EXPIRED, handoff_id), handoff.clone());
        handoff
    }

    // ── Queries ───────────────────────────────────────────────────────────────

    pub fn get_handoff(env: Env, handoff_id: BytesN<32>) -> Handoff {
        Self::get_handoff_internal(&env, &handoff_id)
    }

    /// Return all handoff IDs for a given shipment (in insertion order).
    pub fn get_shipment_handoffs(env: Env, shipment_id: BytesN<32>) -> Vec<BytesN<32>> {
        env.storage()
            .persistent()
            .get(&DataKey::ShipmentHandoffs(shipment_id))
            .unwrap_or(Vec::new(&env))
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

    fn accept_handoff_internal(env: &Env, mut handoff: Handoff) -> Handoff {
        if handoff.status != HandoffStatus::Pending {
            panic!("handoff is not pending");
        }

        handoff.status = HandoffStatus::Accepted;
        handoff.resolved_at = Some(env.ledger().timestamp());

        let handoff_id = handoff.handoff_id.clone();
        let h_key = DataKey::Handoff(handoff_id.clone());
        env.storage().persistent().set(&h_key, &handoff);
        env.storage().persistent().extend_ttl(&h_key, TTL_THRESHOLD, TTL_EXTEND_TO);

        if let Some(registry) = env
            .storage()
            .persistent()
            .get::<DataKey, Address>(&DataKey::ShipmentRegistry)
        {
            let client = ShipmentRegistryClient::new(env, &registry);
            client.update_custodian(
                &handoff.shipment_id,
                &handoff.to,
                &RegistryShipmentStatus::InTransit,
            );
        }

        env.events()
            .publish((EVT_ACCEPTED, handoff_id), handoff.clone());
        handoff
    }

    fn get_handoff_internal(env: &Env, handoff_id: &BytesN<32>) -> Handoff {
        env.storage()
            .persistent()
            .get(&DataKey::Handoff(handoff_id.clone()))
            .expect("handoff not found")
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
    fn test_full_handoff_lifecycle() {
        let env = Env::default();
        env.mock_all_auths();

        let cid = env.register_contract(None, CustodyLedger);
        let client = CustodyLedgerClient::new(&env, &cid);

        let admin = Address::generate(&env);
        client.init(&admin);

        let from = Address::generate(&env);
        let to = Address::generate(&env);

        let handoff = client.initiate_handoff(
            &id(&env, 1),
            &id(&env, 2),
            &from,
            &to,
            &id(&env, 3),
        );
        assert_eq!(handoff.status, HandoffStatus::Pending);

        let accepted = client.accept_handoff(&id(&env, 1));
        assert_eq!(accepted.status, HandoffStatus::Accepted);
    }

    #[test]
    fn test_handoff_rejection() {
        let env = Env::default();
        env.mock_all_auths();

        let cid = env.register_contract(None, CustodyLedger);
        let client = CustodyLedgerClient::new(&env, &cid);

        let admin = Address::generate(&env);
        client.init(&admin);

        let from = Address::generate(&env);
        let to = Address::generate(&env);

        client.initiate_handoff(&id(&env, 4), &id(&env, 5), &from, &to, &id(&env, 6));
        let rejected = client.reject_handoff(&id(&env, 4));
        assert_eq!(rejected.status, HandoffStatus::Rejected);
    }

    #[test]
    fn test_per_shipment_index() {
        let env = Env::default();
        env.mock_all_auths();

        let cid = env.register_contract(None, CustodyLedger);
        let client = CustodyLedgerClient::new(&env, &cid);
        let admin = Address::generate(&env);
        client.init(&admin);

        let shipment_id = id(&env, 10);
        let from = Address::generate(&env);
        let to = Address::generate(&env);

        client.initiate_handoff(&id(&env, 11), &shipment_id, &from, &to, &id(&env, 12));
        client.initiate_handoff(&id(&env, 13), &shipment_id, &to, &from, &id(&env, 14));

        let handoffs = client.get_shipment_handoffs(&shipment_id);
        assert_eq!(handoffs.len(), 2);
    }

    #[test]
    fn test_delegated_handoff_acceptance() {
        use soroban_sdk::testutils::Ledger;

        let env = Env::default();
        env.mock_all_auths();

        let cid = env.register(CustodyLedger, ());
        let client = CustodyLedgerClient::new(&env, &cid);
        let admin = Address::generate(&env);
        client.init(&admin);

        let from = Address::generate(&env);
        let to = Address::generate(&env);
        let scanner = Address::generate(&env);

        let now = env.ledger().timestamp();
        client.grant_delegate(&to, &scanner, &(now + 3600));

        client.initiate_handoff(&id(&env, 21), &id(&env, 22), &from, &to, &id(&env, 23));
        let accepted = client.accept_handoff_as_delegate(&id(&env, 21), &scanner);
        assert_eq!(accepted.status, HandoffStatus::Accepted);
    }
}
