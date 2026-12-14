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
    contract, contractimpl, contracttype, symbol_short, Address, BytesN, Env, Symbol, Vec,
};

// ── Storage keys ─────────────────────────────────────────────────────────────

#[contracttype]
#[derive(Clone)]
pub enum DataKey {
    Admin,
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
        env.storage()
            .persistent()
            .set(&DataKey::HandoffCounter, &0u64);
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
        from.require_auth();

        if env
            .storage()
            .persistent()
            .has(&DataKey::Handoff(handoff_id.clone()))
        {
            panic!("handoff_id already exists");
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

        env.storage()
            .persistent()
            .set(&DataKey::Handoff(handoff_id.clone()), &handoff);

        // Append to per-shipment index
        let mut list: Vec<BytesN<32>> = env
            .storage()
            .persistent()
            .get(&DataKey::ShipmentHandoffs(shipment_id.clone()))
            .unwrap_or(Vec::new(&env));
        list.push_back(handoff_id.clone());
        env.storage()
            .persistent()
            .set(&DataKey::ShipmentHandoffs(shipment_id), &list);

        let count: u64 = env
            .storage()
            .persistent()
            .get(&DataKey::HandoffCounter)
            .unwrap_or(0);
        env.storage()
            .persistent()
            .set(&DataKey::HandoffCounter, &(count + 1));

        env.events()
            .publish((EVT_INITIATED, handoff_id), handoff.clone());
        handoff
    }

    /// Accept a pending handoff. Must be called by the `to` party.
    pub fn accept_handoff(env: Env, handoff_id: BytesN<32>) -> Handoff {
        let mut handoff = Self::get_handoff_internal(&env, &handoff_id);
        handoff.to.require_auth();

        if handoff.status != HandoffStatus::Pending {
            panic!("handoff is not pending");
        }

        handoff.status = HandoffStatus::Accepted;
        handoff.resolved_at = Some(env.ledger().timestamp());

        env.storage()
            .persistent()
            .set(&DataKey::Handoff(handoff_id.clone()), &handoff);
        env.events()
            .publish((EVT_ACCEPTED, handoff_id), handoff.clone());
        handoff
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
}
