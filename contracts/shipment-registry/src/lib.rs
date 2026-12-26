//! # ShipmentRegistry
//!
//! The entry-point contract for the FrostLedger protocol.
//!
//! Every temperature-sensitive shipment begins here. A manufacturer (or
//! authorised operator) calls `create_shipment` to register a new shipment
//! with its allowed temperature/humidity bounds and an off-chain product hash
//! (SHA-256 of the product batch manifest). From that point, every other
//! FrostLedger contract references this shipment by its `shipment_id`.
//!
//! ## Lifecycle
//!
//! ```text
//! create_shipment → Active
//!       │
//!       ├─ breach reported by BreachOracle → Breached
//!       ├─ manually recalled by manufacturer → Recalled
//!       └─ final custodian closes → Delivered
//! ```
//!
//! ## Storage layout
//!
//! | Key | Type | TTL |
//! |-----|------|-----|
//! | `Shipment(id)` | `ShipmentState` | persistent |
//! | `Admin` | `Address` | persistent |
//! | `ShipmentCount` | `u64` | persistent |

#![no_std]

use soroban_sdk::{
    contract, contractimpl, contracttype, symbol_short, Address, BytesN, Env, Symbol,
};

// ── TTL constants ─────────────────────────────────────────────────────────────

const TTL_THRESHOLD: u32 = 100_000;
const TTL_EXTEND_TO: u32 = 518_400;

// ── Storage keys ────────────────────────────────────────────────────────────

#[contracttype]
#[derive(Clone)]
pub enum DataKey {
    Admin,
    CustodyLedger,
    BreachOracle,
    Paused,
    ShipmentCount,
    Shipment(BytesN<32>),
}

// ── Types ────────────────────────────────────────────────────────────────────

/// Status of a shipment throughout its lifecycle.
#[contracttype]
#[derive(Clone, PartialEq, Eq, Debug)]
pub enum ShipmentStatus {
    /// Registered, not yet picked up.
    Registered,
    /// In transit — has at least one custody leg open.
    InTransit,
    /// Successfully delivered to the final recipient.
    Delivered,
    /// A confirmed temperature/condition breach has been recorded.
    Breached,
    /// Recalled by the manufacturer regardless of condition.
    Recalled,
}

/// Full on-chain state for a single shipment.
#[contracttype]
#[derive(Clone, Debug)]
pub struct ShipmentState {
    /// Globally unique 32-byte shipment identifier (chosen by caller).
    pub shipment_id: BytesN<32>,
    /// Address of the entity that created the shipment (manufacturer/operator).
    pub manufacturer: Address,
    /// SHA-256 of the off-chain product batch manifest (links to docs/IPFS/etc).
    pub product_hash: BytesN<32>,
    /// Minimum allowed temperature in tenths of a degree Celsius (e.g. 20 = 2.0 °C).
    pub temp_min_decidegrees: i32,
    /// Maximum allowed temperature in tenths of a degree Celsius (e.g. 80 = 8.0 °C).
    pub temp_max_decidegrees: i32,
    /// Maximum allowed relative humidity in tenths of a percent (e.g. 850 = 85.0 %).
    pub humidity_max_decidegrees: u32,
    /// Stellar ledger timestamp when the shipment was created.
    pub created_at: u64,
    /// Current status.
    pub status: ShipmentStatus,
    /// Number of confirmed breaches recorded by BreachOracle.
    pub breach_count: u32,
    /// Address of the current custodian (updated by CustodyLedger).
    pub current_custodian: Address,
}

// ── Events ───────────────────────────────────────────────────────────────────

const EVT_CREATED: Symbol = symbol_short!("CREATED");
const EVT_STATUS: Symbol = symbol_short!("STATUS");

// ── Contract ─────────────────────────────────────────────────────────────────

#[contract]
pub struct ShipmentRegistry;

#[contractimpl]
impl ShipmentRegistry {
    // ── Admin ────────────────────────────────────────────────────────────────

    /// Initialise the contract. Must be called once after deployment.
    ///
    /// `admin` is the address allowed to update shipment status on behalf of
    /// other FrostLedger contracts (e.g. BreachOracle, CustodyLedger).
    pub fn init(env: Env, admin: Address) {
        if env.storage().persistent().has(&DataKey::Admin) {
            panic!("already initialised");
        }
        env.storage().persistent().set(&DataKey::Admin, &admin);
        env.storage().persistent().extend_ttl(&DataKey::Admin, TTL_THRESHOLD, TTL_EXTEND_TO);
        env.storage().persistent().set(&DataKey::ShipmentCount, &0u64);
        env.storage().persistent().extend_ttl(&DataKey::ShipmentCount, TTL_THRESHOLD, TTL_EXTEND_TO);
    }

    /// Configure trusted CustodyLedger and BreachOracle contracts that may
    /// update custodian and breach status directly via cross-contract calls.
    pub fn set_integrations(env: Env, custody_ledger: Address, breach_oracle: Address) {
        Self::require_admin(&env);
        env.storage().persistent().set(&DataKey::CustodyLedger, &custody_ledger);
        env.storage().persistent().extend_ttl(&DataKey::CustodyLedger, TTL_THRESHOLD, TTL_EXTEND_TO);
        env.storage().persistent().set(&DataKey::BreachOracle, &breach_oracle);
        env.storage().persistent().extend_ttl(&DataKey::BreachOracle, TTL_THRESHOLD, TTL_EXTEND_TO);
    }

    pub fn set_paused(env: Env, paused: bool) {
        Self::require_admin(&env);
        env.storage().persistent().set(&DataKey::Paused, &paused);
        env.storage().persistent().extend_ttl(&DataKey::Paused, TTL_THRESHOLD, TTL_EXTEND_TO);
    }

    pub fn is_paused(env: Env) -> bool {
        env.storage().persistent().get(&DataKey::Paused).unwrap_or(false)
    }

    // ── Shipment management ──────────────────────────────────────────────────

    /// Register a new shipment.
    ///
    /// The caller must authenticate as `manufacturer`. The `shipment_id` must
    /// be globally unique — callers should use the SHA-256 of
    /// `(manufacturer_address || batch_number || timestamp)`.
    ///
    /// Temperature values are in **tenths of a degree Celsius** to avoid
    /// floating-point. For 2–8 °C vaccines: `temp_min = 20`, `temp_max = 80`.
    pub fn create_shipment(
        env: Env,
        shipment_id: BytesN<32>,
        manufacturer: Address,
        product_hash: BytesN<32>,
        temp_min_decidegrees: i32,
        temp_max_decidegrees: i32,
        humidity_max_decidegrees: u32,
    ) -> ShipmentState {
        if Self::is_paused(env.clone()) {
            panic!("contract is paused");
        }
        manufacturer.require_auth();

        if temp_min_decidegrees >= temp_max_decidegrees {
            panic!("temp_min must be less than temp_max");
        }
        if env.storage().persistent().has(&DataKey::Shipment(shipment_id.clone())) {
            panic!("shipment_id already exists");
        }

        let now = env.ledger().timestamp();
        let state = ShipmentState {
            shipment_id: shipment_id.clone(),
            manufacturer: manufacturer.clone(),
            product_hash,
            temp_min_decidegrees,
            temp_max_decidegrees,
            humidity_max_decidegrees,
            created_at: now,
            status: ShipmentStatus::Registered,
            breach_count: 0,
            current_custodian: manufacturer,
        };

        let key = DataKey::Shipment(shipment_id.clone());
        env.storage().persistent().set(&key, &state);
        env.storage().persistent().extend_ttl(&key, TTL_THRESHOLD, TTL_EXTEND_TO);

        let count: u64 = env
            .storage()
            .persistent()
            .get(&DataKey::ShipmentCount)
            .unwrap_or(0);
        env.storage()
            .persistent()
            .set(&DataKey::ShipmentCount, &(count + 1));
        env.storage().persistent().extend_ttl(&DataKey::ShipmentCount, TTL_THRESHOLD, TTL_EXTEND_TO);

        env.events()
            .publish((EVT_CREATED, shipment_id), state.clone());

        state
    }

    /// Update the current custodian. Called by CustodyLedger after a handoff
    /// (or by admin if CustodyLedger is not configured).
    pub fn update_custodian(
        env: Env,
        shipment_id: BytesN<32>,
        new_custodian: Address,
        new_status: ShipmentStatus,
    ) {
        Self::require_integration_or_admin(&env, DataKey::CustodyLedger);
        let mut state = Self::get_shipment_internal(&env, &shipment_id);
        state.current_custodian = new_custodian;
        state.status = new_status;
        let key = DataKey::Shipment(shipment_id.clone());
        env.storage().persistent().set(&key, &state);
        env.storage().persistent().extend_ttl(&key, TTL_THRESHOLD, TTL_EXTEND_TO);
        env.events()
            .publish((EVT_STATUS, shipment_id), state.status);
    }

    /// Increment the breach counter. Called by BreachOracle
    /// (or by admin if BreachOracle is not configured).
    pub fn record_breach(env: Env, shipment_id: BytesN<32>) {
        Self::require_integration_or_admin(&env, DataKey::BreachOracle);
        let mut state = Self::get_shipment_internal(&env, &shipment_id);
        state.breach_count += 1;
        state.status = ShipmentStatus::Breached;
        let key = DataKey::Shipment(shipment_id.clone());
        env.storage().persistent().set(&key, &state);
        env.storage().persistent().extend_ttl(&key, TTL_THRESHOLD, TTL_EXTEND_TO);
        env.events()
            .publish((EVT_STATUS, shipment_id), ShipmentStatus::Breached);
    }

    /// Mark a shipment as delivered. Called by the current custodian.
    pub fn deliver(env: Env, shipment_id: BytesN<32>) {
        let state = Self::get_shipment_internal(&env, &shipment_id);
        state.current_custodian.require_auth();
        let mut updated = state;
        updated.status = ShipmentStatus::Delivered;
        let key = DataKey::Shipment(shipment_id.clone());
        env.storage().persistent().set(&key, &updated);
        env.storage().persistent().extend_ttl(&key, TTL_THRESHOLD, TTL_EXTEND_TO);
        env.events()
            .publish((EVT_STATUS, shipment_id), ShipmentStatus::Delivered);
    }

    /// Recall a shipment. Only the original manufacturer may do this.
    pub fn recall(env: Env, shipment_id: BytesN<32>) {
        let state = Self::get_shipment_internal(&env, &shipment_id);
        state.manufacturer.require_auth();
        let mut updated = state;
        updated.status = ShipmentStatus::Recalled;
        let key = DataKey::Shipment(shipment_id.clone());
        env.storage().persistent().set(&key, &updated);
        env.storage().persistent().extend_ttl(&key, TTL_THRESHOLD, TTL_EXTEND_TO);
        env.events()
            .publish((EVT_STATUS, shipment_id), ShipmentStatus::Recalled);
    }

    // ── Queries ──────────────────────────────────────────────────────────────

    /// Retrieve the full state of a shipment.
    pub fn get_shipment(env: Env, shipment_id: BytesN<32>) -> ShipmentState {
        Self::get_shipment_internal(&env, &shipment_id)
    }

    /// Total number of shipments ever registered.
    pub fn shipment_count(env: Env) -> u64 {
        env.storage()
            .persistent()
            .get(&DataKey::ShipmentCount)
            .unwrap_or(0)
    }

    // ── Internal helpers ─────────────────────────────────────────────────────

    fn require_admin(env: &Env) {
        let admin: Address = env
            .storage()
            .persistent()
            .get(&DataKey::Admin)
            .expect("not initialised");
        admin.require_auth();
        env.storage().persistent().extend_ttl(&DataKey::Admin, TTL_THRESHOLD, TTL_EXTEND_TO);
    }

    fn require_integration_or_admin(env: &Env, key: DataKey) {
        if let Some(contract) = env.storage().persistent().get::<DataKey, Address>(&key) {
            contract.require_auth();
            env.storage().persistent().extend_ttl(&key, TTL_THRESHOLD, TTL_EXTEND_TO);
        } else {
            Self::require_admin(env);
        }
    }

    fn get_shipment_internal(env: &Env, shipment_id: &BytesN<32>) -> ShipmentState {
        env.storage()
            .persistent()
            .get(&DataKey::Shipment(shipment_id.clone()))
            .expect("shipment not found")
    }
}

// ── Tests ─────────────────────────────────────────────────────────────────────

#[cfg(test)]
mod tests {
    use super::*;
    use soroban_sdk::{
        testutils::{Address as _, Ledger},
        Address, BytesN, Env,
    };

    fn make_id(env: &Env, seed: u8) -> BytesN<32> {
        BytesN::from_array(env, &[seed; 32])
    }

    #[test]
    fn test_create_and_retrieve() {
        let env = Env::default();
        env.mock_all_auths();

        let contract_id = env.register_contract(None, ShipmentRegistry);
        let client = ShipmentRegistryClient::new(&env, &contract_id);

        let admin = Address::generate(&env);
        client.init(&admin);

        let manufacturer = Address::generate(&env);
        let shipment_id = make_id(&env, 1);
        let product_hash = make_id(&env, 2);

        let state = client.create_shipment(
            &shipment_id,
            &manufacturer,
            &product_hash,
            &20,  // 2.0 °C
            &80,  // 8.0 °C
            &850, // 85.0 %
        );

        assert_eq!(state.status, ShipmentStatus::Registered);
        assert_eq!(state.breach_count, 0);
        assert_eq!(state.temp_min_decidegrees, 20);
        assert_eq!(state.temp_max_decidegrees, 80);

        let retrieved = client.get_shipment(&shipment_id);
        assert_eq!(retrieved.shipment_id, shipment_id);
    }

    #[test]
    fn test_breach_increments_count() {
        let env = Env::default();
        env.mock_all_auths();

        let contract_id = env.register_contract(None, ShipmentRegistry);
        let client = ShipmentRegistryClient::new(&env, &contract_id);

        let admin = Address::generate(&env);
        client.init(&admin);

        let manufacturer = Address::generate(&env);
        let shipment_id = make_id(&env, 3);
        let product_hash = make_id(&env, 4);

        client.create_shipment(&shipment_id, &manufacturer, &product_hash, &20, &80, &850);
        client.record_breach(&shipment_id);

        let state = client.get_shipment(&shipment_id);
        assert_eq!(state.breach_count, 1);
        assert_eq!(state.status, ShipmentStatus::Breached);
    }

    #[test]
    #[should_panic(expected = "shipment_id already exists")]
    fn test_duplicate_shipment_id_rejected() {
        let env = Env::default();
        env.mock_all_auths();

        let contract_id = env.register_contract(None, ShipmentRegistry);
        let client = ShipmentRegistryClient::new(&env, &contract_id);

        let admin = Address::generate(&env);
        client.init(&admin);

        let manufacturer = Address::generate(&env);
        let shipment_id = make_id(&env, 5);
        let product_hash = make_id(&env, 6);

        client.create_shipment(&shipment_id, &manufacturer, &product_hash, &20, &80, &850);
        client.create_shipment(&shipment_id, &manufacturer, &product_hash, &20, &80, &850);
    }

    #[test]
    fn test_shipment_count_increments() {
        let env = Env::default();
        env.mock_all_auths();

        let contract_id = env.register_contract(None, ShipmentRegistry);
        let client = ShipmentRegistryClient::new(&env, &contract_id);

        let admin = Address::generate(&env);
        client.init(&admin);

        let manufacturer = Address::generate(&env);
        let product_hash = make_id(&env, 7);

        for i in 0u8..5 {
            client.create_shipment(
                &make_id(&env, i + 10),
                &manufacturer,
                &product_hash,
                &20,
                &80,
                &850,
            );
        }

        assert_eq!(client.shipment_count(), 5);
    }
}
