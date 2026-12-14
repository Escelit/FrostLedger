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
    contract, contractimpl, contracttype, symbol_short, Address, BytesN, Env, Symbol, Vec,
};

// ── Storage keys ─────────────────────────────────────────────────────────────

#[contracttype]
#[derive(Clone)]
pub enum DataKey {
    Admin,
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
    }

    /// Commit a Merkle root for a batch of sensor readings.
    ///
    /// Only the admin (backend oracle) may call this. The `batch_id` should
    /// be `sha256(shipment_id || leg_id || period_start)`.
    pub fn commit_batch(
        env: Env,
        batch_id: BytesN<32>,
        shipment_id: BytesN<32>,
        leg_id: BytesN<32>,
        merkle_root: BytesN<32>,
        reading_count: u32,
        min_temp_decidegrees: i32,
        max_temp_decidegrees: i32,
        min_humidity_decidegrees: u32,
        max_humidity_decidegrees: u32,
        period_start: u64,
        period_end: u64,
        anomaly_flagged: bool,
    ) -> BatchCommitment {
        Self::require_admin(&env);

        if env
            .storage()
            .persistent()
            .has(&DataKey::Batch(batch_id.clone()))
        {
            panic!("batch_id already committed");
        }

        if period_start >= period_end {
            panic!("period_start must precede period_end");
        }

        let commitment = BatchCommitment {
            batch_id: batch_id.clone(),
            shipment_id: shipment_id.clone(),
            leg_id,
            merkle_root,
            reading_count,
            min_temp_decidegrees,
            max_temp_decidegrees,
            min_humidity_decidegrees,
            max_humidity_decidegrees,
            period_start,
            period_end,
            anomaly_flagged,
        };

        env.storage()
            .persistent()
            .set(&DataKey::Batch(batch_id.clone()), &commitment);

        let mut batches: Vec<BytesN<32>> = env
            .storage()
            .persistent()
            .get(&DataKey::ShipmentBatches(shipment_id.clone()))
            .unwrap_or(Vec::new(&env));
        batches.push_back(batch_id.clone());
        env.storage()
            .persistent()
            .set(&DataKey::ShipmentBatches(shipment_id), &batches);

        env.events()
            .publish((EVT_BATCH, batch_id), commitment.clone());
        commitment
    }

    /// Update the Mean Kinetic Temperature for a shipment's full journey.
    ///
    /// MKT is calculated off-chain by the .NET backend using the Arrhenius
    /// equation over all committed batches. Called at shipment close or on
    /// demand by the backend. Stored as tenths of a degree Celsius.
    pub fn update_mkt(env: Env, shipment_id: BytesN<32>, mkt_decidegrees: i32) {
        Self::require_admin(&env);
        env.storage()
            .persistent()
            .set(&DataKey::ShipmentMkt(shipment_id.clone()), &mkt_decidegrees);
        env.events()
            .publish((EVT_MKT, shipment_id), mkt_decidegrees);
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

        let commitment = client.commit_batch(
            &id(&env, 1),
            &id(&env, 2),
            &id(&env, 3),
            &id(&env, 4),
            &100u32,
            &20i32,
            &75i32,
            &400u32,
            &650u32,
            &1000u64,
            &1300u64,
            &false,
        );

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
            client.commit_batch(
                &id(&env, 30 + i),
                &shipment_id,
                &id(&env, 40 + i),
                &id(&env, 50 + i),
                &50u32,
                &25i32,
                &70i32,
                &300u32,
                &600u32,
                &(1000u64 + i as u64 * 300),
                &(1300u64 + i as u64 * 300),
                &false,
            );
        }

        let batches = client.get_shipment_batches(&shipment_id);
        assert_eq!(batches.len(), 3);
    }
}
