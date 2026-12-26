//! # ConditionPassport
//!
//! Stores cryptographic commitments to sensor reading batches.
//!
//! Raw sensor readings are **never stored on-chain** — that would be
//! prohibitively expensive and unnecessary. Instead, the backend:
//!
//! 1. Collects N readings (default: 5-minute batches).
//! 2. Builds a Merkle tree where each leaf is `sha256(timestamp || temp || humidity || device_id)`.
//! 3. Commits the **Merkle root** to this contract along with summary statistics.
//!
//! Anyone can later verify that a specific reading belongs to a committed batch
//! by providing the reading and its Merkle proof path, then calling
//! `verify_reading` which recomputes the root on-chain and checks it matches.
//!
//! ## Mean Kinetic Temperature (MKT)
//!
//! MKT is the regulatory-standard single equivalent temperature for a
//! variable temperature history. It is calculated off-chain by the .NET
//! backend and committed here as a summary field. Regulators and auditors
//! can trust the MKT because every underlying batch root is committed and
//! individually verifiable.

#![no_std]

use soroban_sdk::{
    contract, contractclient, contractimpl, contracttype, symbol_short, Address, Bytes, BytesN,
    Env, Symbol, Vec,
};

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
    ZkVerifier,
    SessionKey(Address),                    // delegate -> expires_at (u64)
    Paused,
    Batch(BytesN<32>),                      // batch_id → BatchCommitment
    ShipmentBatches(BytesN<32>),            // shipment_id → Vec<batch_id>
    ShipmentMkt(BytesN<32>),               // shipment_id → mkt_decidegrees (i32)
}

// ── Types ─────────────────────────────────────────────────────────────────────

/// A single committed batch of sensor readings for one custody leg.
#[contracttype]
#[derive(Clone, Debug)]
pub struct BatchCommitment {
    pub batch_id: BytesN<32>,
    pub shipment_id: BytesN<32>,
    /// The custody leg this batch belongs to (matches a CustodyLedger handoff_id).
    pub leg_id: BytesN<32>,
    /// Merkle root of all readings in this batch.
    pub merkle_root: BytesN<32>,
    /// Number of individual readings in this batch.
    pub reading_count: u32,
    /// Minimum temperature in this batch, in tenths of a degree Celsius.
    pub min_temp_decidegrees: i32,
    /// Maximum temperature in this batch, in tenths of a degree Celsius.
    pub max_temp_decidegrees: i32,
    /// Minimum humidity in this batch, in tenths of a percent.
    pub min_humidity_decidegrees: u32,
    /// Maximum humidity in this batch, in tenths of a percent.
    pub max_humidity_decidegrees: u32,
    /// Ledger timestamp of the first reading in this batch.
    pub period_start: u64,
    /// Ledger timestamp of the last reading in this batch.
    pub period_end: u64,
    /// True if the .NET anomaly detector flagged any reading in this batch.
    pub anomaly_flagged: bool,
}

// ── Events ────────────────────────────────────────────────────────────────────

const EVT_BATCH: Symbol = symbol_short!("BATCH");
const EVT_MKT: Symbol = symbol_short!("MKT");

// ── Contract ──────────────────────────────────────────────────────────────────

#[contract]
pub struct ConditionPassport;

#[contractimpl]
impl ConditionPassport {
    pub fn init(env: Env, admin: Address) {
        if env.storage().persistent().has(&DataKey::Admin) {
            panic!("already initialised");
        }
        env.storage().persistent().set(&DataKey::Admin, &admin);
        env.storage().persistent().extend_ttl(&DataKey::Admin, TTL_THRESHOLD, TTL_EXTEND_TO);
    }

    pub fn set_zk_verifier(env: Env, verifier: Address) {
        Self::require_admin(&env);
        env.storage().persistent().set(&DataKey::ZkVerifier, &verifier);
        env.storage().persistent().extend_ttl(&DataKey::ZkVerifier, TTL_THRESHOLD, TTL_EXTEND_TO);
    }

    /// Grant a scoped session key to an IoT edge gateway so it can commit
    /// batches without holding the master admin key.
    pub fn grant_session_key(env: Env, delegate: Address, expires_at: u64) {
        Self::require_admin(&env);
        let key = DataKey::SessionKey(delegate);
        env.storage().persistent().set(&key, &expires_at);
        env.storage().persistent().extend_ttl(&key, TTL_THRESHOLD, TTL_EXTEND_TO);
    }

    pub fn revoke_session_key(env: Env, delegate: Address) {
        Self::require_admin(&env);
        env.storage().persistent().remove(&DataKey::SessionKey(delegate));
    }

    pub fn set_paused(env: Env, paused: bool) {
        Self::require_admin(&env);
        env.storage().persistent().set(&DataKey::Paused, &paused);
        env.storage().persistent().extend_ttl(&DataKey::Paused, TTL_THRESHOLD, TTL_EXTEND_TO);
    }

    pub fn is_paused(env: Env) -> bool {
        env.storage().persistent().get(&DataKey::Paused).unwrap_or(false)
    }

    /// Commit a Merkle root for a batch of sensor readings.
    ///
    /// Only the admin (backend oracle) may call this. The `batch_id` should
    /// be `sha256(shipment_id || leg_id || period_start)`.
    pub fn commit_batch(env: Env, commitment: BatchCommitment) -> BatchCommitment {
        Self::require_admin(&env);
        Self::commit_batch_internal(&env, commitment)
    }

    /// Commit a batch using an authorized IoT gateway session key.
    pub fn commit_batch_with_session(
        env: Env,
        delegate: Address,
        commitment: BatchCommitment,
    ) -> BatchCommitment {
        delegate.require_auth();
        let expires_at: u64 = env
            .storage()
            .persistent()
            .get(&DataKey::SessionKey(delegate))
            .expect("session key expired or invalid");
        if env.ledger().timestamp() > expires_at {
            panic!("session key expired or invalid");
        }
        Self::commit_batch_internal(&env, commitment)
    }

    /// Permissionlessly commit a batch accompanied by a valid ZK proof.
    pub fn commit_batch_with_proof(
        env: Env,
        commitment: BatchCommitment,
        proof: Bytes,
        public_inputs: Bytes,
    ) -> BatchCommitment {
        let verifier: Address = env
            .storage()
            .persistent()
            .get(&DataKey::ZkVerifier)
            .expect("zk verifier not configured");
        let zk_client = ZkVerifierClient::new(&env, &verifier);
        if !zk_client.verify_proof(&proof, &public_inputs) {
            panic!("invalid zk proof");
        }
        Self::commit_batch_internal(&env, commitment)
    }

    /// Update the Mean Kinetic Temperature for a shipment's full journey.
    ///
    /// MKT is calculated off-chain by the .NET backend using the Arrhenius
    /// equation over all committed batches. Called at shipment close or on
    /// demand by the backend. Stored as tenths of a degree Celsius.
    pub fn update_mkt(env: Env, shipment_id: BytesN<32>, mkt_decidegrees: i32) {
        Self::require_admin(&env);
        let key = DataKey::ShipmentMkt(shipment_id.clone());
        env.storage().persistent().set(&key, &mkt_decidegrees);
        env.storage().persistent().extend_ttl(&key, TTL_THRESHOLD, TTL_EXTEND_TO);
        env.events()
            .publish((EVT_MKT, shipment_id), mkt_decidegrees);
    }

    /// Verify on-chain that a specific sensor reading belongs to a committed batch.
    ///
    /// Leaf layout matches `MerkleTree.cs`:
    /// `sha256(timestamp_unix_ms_le || temp_decidegrees_le || humidity_decidegrees_le || device_id_utf8)`
    pub fn verify_reading(
        env: Env,
        batch_id: BytesN<32>,
        timestamp_unix_ms: i64,
        temp_decidegrees: i32,
        humidity_decidegrees: i32,
        device_id: Bytes,
        proof_hashes: Vec<BytesN<32>>,
        proof_is_right: Vec<bool>,
    ) -> bool {
        if proof_hashes.len() != proof_is_right.len() {
            panic!("proof_hashes and proof_is_right length mismatch");
        }

        let commitment = Self::get_batch(env.clone(), batch_id);

        let mut leaf_buf = Bytes::new(&env);
        leaf_buf.extend_from_slice(&timestamp_unix_ms.to_le_bytes());
        leaf_buf.extend_from_slice(&temp_decidegrees.to_le_bytes());
        leaf_buf.extend_from_slice(&humidity_decidegrees.to_le_bytes());
        leaf_buf.append(&device_id);

        let mut current: BytesN<32> = env.crypto().sha256(&leaf_buf).into();

        for i in 0..proof_hashes.len() {
            let sibling = proof_hashes.get(i).unwrap();
            let is_right = proof_is_right.get(i).unwrap();

            let mut pair = Bytes::new(&env);
            if is_right {
                pair.extend_from_slice(&current.to_array());
                pair.extend_from_slice(&sibling.to_array());
            } else {
                pair.extend_from_slice(&sibling.to_array());
                pair.extend_from_slice(&current.to_array());
            }
            current = env.crypto().sha256(&pair).into();
        }

        current == commitment.merkle_root
    }

    // ── Queries ───────────────────────────────────────────────────────────────

    pub fn get_batch(env: Env, batch_id: BytesN<32>) -> BatchCommitment {
        env.storage()
            .persistent()
            .get(&DataKey::Batch(batch_id))
            .expect("batch not found")
    }

    pub fn get_shipment_batches(env: Env, shipment_id: BytesN<32>) -> Vec<BytesN<32>> {
        env.storage()
            .persistent()
            .get(&DataKey::ShipmentBatches(shipment_id))
            .unwrap_or(Vec::new(&env))
    }

    pub fn get_mkt(env: Env, shipment_id: BytesN<32>) -> Option<i32> {
        env.storage()
            .persistent()
            .get(&DataKey::ShipmentMkt(shipment_id))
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

    fn commit_batch_internal(env: &Env, commitment: BatchCommitment) -> BatchCommitment {
        Self::require_not_paused(env);

        let batch_id = commitment.batch_id.clone();
        let shipment_id = commitment.shipment_id.clone();

        if env
            .storage()
            .persistent()
            .has(&DataKey::Batch(batch_id.clone()))
        {
            panic!("batch_id already committed");
        }

        if commitment.reading_count == 0 {
            panic!("reading_count must be positive");
        }

        if commitment.period_start >= commitment.period_end {
            panic!("period_start must precede period_end");
        }

        let b_key = DataKey::Batch(batch_id.clone());
        env.storage().persistent().set(&b_key, &commitment);
        env.storage().persistent().extend_ttl(&b_key, TTL_THRESHOLD, TTL_EXTEND_TO);

        let s_key = DataKey::ShipmentBatches(shipment_id);
        let mut batches: Vec<BytesN<32>> = env
            .storage()
            .persistent()
            .get(&s_key)
            .unwrap_or(Vec::new(env));
        batches.push_back(batch_id.clone());
        env.storage().persistent().set(&s_key, &batches);
        env.storage().persistent().extend_ttl(&s_key, TTL_THRESHOLD, TTL_EXTEND_TO);

        env.events()
            .publish((EVT_BATCH, batch_id), commitment.clone());
        commitment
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
    fn test_commit_and_retrieve_batch() {
        let env = Env::default();
        env.mock_all_auths();

        let cid = env.register_contract(None, ConditionPassport);
        let client = ConditionPassportClient::new(&env, &cid);
        let admin = Address::generate(&env);
        client.init(&admin);

        let commitment = client.commit_batch(&BatchCommitment {
            batch_id: id(&env, 1),
            shipment_id: id(&env, 2),
            leg_id: id(&env, 3),
            merkle_root: id(&env, 4),
            reading_count: 100u32,
            min_temp_decidegrees: 20i32,
            max_temp_decidegrees: 75i32,
            min_humidity_decidegrees: 400u32,
            max_humidity_decidegrees: 650u32,
            period_start: 1000u64,
            period_end: 1300u64,
            anomaly_flagged: false,
        });

        assert_eq!(commitment.reading_count, 100);
        assert!(!commitment.anomaly_flagged);

        let retrieved = client.get_batch(&id(&env, 1));
        assert_eq!(retrieved.min_temp_decidegrees, 20);
    }

    #[test]
    fn test_mkt_update() {
        let env = Env::default();
        env.mock_all_auths();

        let cid = env.register_contract(None, ConditionPassport);
        let client = ConditionPassportClient::new(&env, &cid);
        let admin = Address::generate(&env);
        client.init(&admin);

        let shipment_id = id(&env, 10);
        client.update_mkt(&shipment_id, &45i32); // 4.5 °C

        let mkt = client.get_mkt(&shipment_id);
        assert_eq!(mkt, Some(45));
    }

    #[test]
    fn test_shipment_batch_index() {
        let env = Env::default();
        env.mock_all_auths();

        let cid = env.register_contract(None, ConditionPassport);
        let client = ConditionPassportClient::new(&env, &cid);
        let admin = Address::generate(&env);
        client.init(&admin);

        let shipment_id = id(&env, 20);

        for i in 0u8..3 {
            client.commit_batch(&BatchCommitment {
                batch_id: id(&env, 30 + i),
                shipment_id: shipment_id.clone(),
                leg_id: id(&env, 40 + i),
                merkle_root: id(&env, 50 + i),
                reading_count: 50u32,
                min_temp_decidegrees: 25i32,
                max_temp_decidegrees: 70i32,
                min_humidity_decidegrees: 300u32,
                max_humidity_decidegrees: 600u32,
                period_start: 1000u64 + i as u64 * 300,
                period_end: 1300u64 + i as u64 * 300,
                anomaly_flagged: false,
            });
        }

        let batches = client.get_shipment_batches(&shipment_id);
        assert_eq!(batches.len(), 3);
    }

    fn leaf_hash(env: &Env, ts: i64, temp: i32, hum: i32, dev: &[u8]) -> BytesN<32> {
        let mut buf = Bytes::new(env);
        buf.extend_from_slice(&ts.to_le_bytes());
        buf.extend_from_slice(&temp.to_le_bytes());
        buf.extend_from_slice(&hum.to_le_bytes());
        buf.extend_from_slice(dev);
        env.crypto().sha256(&buf).into()
    }

    #[test]
    fn test_verify_reading_valid_and_tampered() {
        let env = Env::default();
        env.mock_all_auths();

        let cid = env.register(ConditionPassport, ());
        let client = ConditionPassportClient::new(&env, &cid);
        let admin = Address::generate(&env);
        client.init(&admin);

        let dev = b"SENSOR-01";
        let h0 = leaf_hash(&env, 1_700_000_000_000, 42, 550, dev);
        let h1 = leaf_hash(&env, 1_700_000_060_000, 45, 560, dev);

        let mut pair = Bytes::new(&env);
        pair.extend_from_slice(&h0.to_array());
        pair.extend_from_slice(&h1.to_array());
        let root: BytesN<32> = env.crypto().sha256(&pair).into();

        let batch_id = id(&env, 99);
        client.commit_batch(&BatchCommitment {
            batch_id: batch_id.clone(),
            shipment_id: id(&env, 100),
            leg_id: id(&env, 101),
            merkle_root: root,
            reading_count: 2,
            min_temp_decidegrees: 42,
            max_temp_decidegrees: 45,
            min_humidity_decidegrees: 550,
            max_humidity_decidegrees: 560,
            period_start: 1_700_000_000,
            period_end: 1_700_000_060,
            anomaly_flagged: false,
        });

        let mut proof_hashes = Vec::new(&env);
        proof_hashes.push_back(h1.clone());
        let mut proof_is_right = Vec::new(&env);
        proof_is_right.push_back(true);

        let dev_bytes = Bytes::from_slice(&env, dev);
        assert!(client.verify_reading(
            &batch_id,
            &1_700_000_000_000,
            &42,
            &550,
            &dev_bytes,
            &proof_hashes,
            &proof_is_right,
        ));

        // Tampered temperature must fail verification
        assert!(!client.verify_reading(
            &batch_id,
            &1_700_000_000_000,
            &99,
            &550,
            &dev_bytes,
            &proof_hashes,
            &proof_is_right,
        ));
    }

    #[contract]
    pub struct MockPassportZkVerifier;

    #[contractimpl]
    impl MockPassportZkVerifier {
        pub fn verify_proof(_env: Env, proof: Bytes, _public_inputs: Bytes) -> bool {
            proof.len() > 0 && proof.get(0) == Some(1)
        }
    }

    #[test]
    fn test_session_key_and_zk_batch_commit() {
        use soroban_sdk::testutils::Ledger;

        let env = Env::default();
        env.mock_all_auths();

        let cid = env.register(ConditionPassport, ());
        let client = ConditionPassportClient::new(&env, &cid);
        let admin = Address::generate(&env);
        client.init(&admin);

        let gateway = Address::generate(&env);
        let now = env.ledger().timestamp();
        client.grant_session_key(&gateway, &(now + 600));

        let committed = client.commit_batch_with_session(
            &gateway,
            &BatchCommitment {
                batch_id: id(&env, 120),
                shipment_id: id(&env, 121),
                leg_id: id(&env, 122),
                merkle_root: id(&env, 123),
                reading_count: 10,
                min_temp_decidegrees: 30,
                max_temp_decidegrees: 60,
                min_humidity_decidegrees: 400,
                max_humidity_decidegrees: 600,
                period_start: 1000,
                period_end: 1300,
                anomaly_flagged: false,
            },
        );
        assert_eq!(committed.reading_count, 10);

        let verifier_id = env.register(MockPassportZkVerifier, ());
        client.set_zk_verifier(&verifier_id);
        let zk_committed = client.commit_batch_with_proof(
            &BatchCommitment {
                batch_id: id(&env, 124),
                shipment_id: id(&env, 121),
                leg_id: id(&env, 122),
                merkle_root: id(&env, 125),
                reading_count: 15,
                min_temp_decidegrees: 32,
                max_temp_decidegrees: 65,
                min_humidity_decidegrees: 410,
                max_humidity_decidegrees: 610,
                period_start: 1300,
                period_end: 1600,
                anomaly_flagged: false,
            },
            &Bytes::from_slice(&env, &[1, 9]),
            &Bytes::from_slice(&env, &[7]),
        );
        assert_eq!(zk_committed.reading_count, 15);
    }
}
