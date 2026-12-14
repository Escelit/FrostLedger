//! # InsuranceVault
//!
//! Parametric insurance for cold chain shipments.
//!
//! An insurer funds a vault with USDC. A shipper purchases a policy by paying
//! a premium. When the BreachOracle confirms (or leaves uncontested) a breach
//! against the insured shipment, **anyone** may call `trigger_payout` and the
//! vault releases the payout amount to the policy beneficiary automatically —
//! no adjuster, no claim form, no waiting.
//!
//! ## Policy lifecycle
//!
//! ```text
//! create_policy   → Created   (insurer funds vault)
//! pay_premium     → Active    (shipper pays premium; policy is live)
//! trigger_payout  → PaidOut   (breach confirmed; payout released to beneficiary)
//! expire_policy   → Expired   (shipment delivered with no breach; premium released to insurer)
//! ```
//!
//! ## Breach threshold
//!
//! Each policy sets a `min_breach_duration_seconds`. Only breaches longer than
//! this threshold (as reported by BreachOracle) will trigger a payout. This
//! prevents micro-excursions from triggering payouts for products where brief
//! deviations are acceptable.
//!
//! ## Token interface
//!
//! Uses Stellar's SAC (Stellar Asset Contract) token interface for USDC.
//! In tests, a mock token contract is used.

#![no_std]

use soroban_sdk::{
    contract, contractimpl, contracttype, symbol_short, token, Address, BytesN, Env, Symbol,
};

// ── Storage keys ─────────────────────────────────────────────────────────────

#[contracttype]
#[derive(Clone)]
pub enum DataKey {
    Admin,
    UsdcToken,
    Policy(BytesN<32>),
}

// ── Types ─────────────────────────────────────────────────────────────────────

#[contracttype]
#[derive(Clone, PartialEq, Eq, Debug)]
pub enum PolicyStatus {
    /// Vault funded by insurer, waiting for premium payment.
    Created,
    /// Premium paid; coverage is active.
    Active,
    /// Breach confirmed; payout has been released.
    PaidOut,
    /// Shipment delivered without breach; premium returned to insurer.
    Expired,
    /// Policy cancelled before activation; vault refunded to insurer.
    Cancelled,
}

#[contracttype]
#[derive(Clone, Debug)]
pub struct Policy {
    pub policy_id: BytesN<32>,
    pub shipment_id: BytesN<32>,
    /// Party that funded the vault (insurer or self-insuring shipper).
    pub insurer: Address,
    /// Party that receives the payout on a confirmed breach.
    pub beneficiary: Address,
    /// Premium amount in USDC stroops (1 USDC = 10_000_000 stroops).
    pub premium_stroops: i128,
    /// Payout amount in USDC stroops.
    pub payout_stroops: i128,
    /// Only breaches lasting at least this many seconds trigger a payout.
    pub min_breach_duration_seconds: u32,
    pub status: PolicyStatus,
    pub created_at: u64,
    pub paid_out_at: Option<u64>,
    /// The BreachOracle breach_id that triggered the payout (if any).
    pub triggering_breach_id: Option<BytesN<32>>,
}

// ── Events ────────────────────────────────────────────────────────────────────

const EVT_CREATED: Symbol = symbol_short!("CREATED");
const EVT_ACTIVE: Symbol = symbol_short!("ACTIVE");
const EVT_PAYOUT: Symbol = symbol_short!("PAYOUT");
const EVT_EXPIRED: Symbol = symbol_short!("EXPIRED");

// ── Contract ──────────────────────────────────────────────────────────────────

#[contract]
pub struct InsuranceVault;

#[contractimpl]
impl InsuranceVault {
    pub fn init(env: Env, admin: Address, usdc_token: Address) {
        if env.storage().persistent().has(&DataKey::Admin) {
            panic!("already initialised");
        }
        env.storage().persistent().set(&DataKey::Admin, &admin);
        env.storage()
            .persistent()
            .set(&DataKey::UsdcToken, &usdc_token);
    }

    /// Create a policy and fund the vault.
    ///
    /// The insurer transfers `payout_stroops` of USDC to this contract.
    /// The policy is now `Created` and waiting for the shipper to pay the premium.
    pub fn create_policy(
        env: Env,
        policy_id: BytesN<32>,
        shipment_id: BytesN<32>,
        insurer: Address,
        beneficiary: Address,
        premium_stroops: i128,
        payout_stroops: i128,
        min_breach_duration_seconds: u32,
    ) -> Policy {
        insurer.require_auth();

        if env
            .storage()
            .persistent()
            .has(&DataKey::Policy(policy_id.clone()))
        {
            panic!("policy_id already exists");
        }

        if payout_stroops <= 0 || premium_stroops <= 0 {
            panic!("amounts must be positive");
        }

        // Pull payout amount from insurer into this contract
        let usdc: Address = env
            .storage()
            .persistent()
            .get(&DataKey::UsdcToken)
            .expect("not initialised");
        let token_client = token::Client::new(&env, &usdc);
        token_client.transfer(&insurer, &env.current_contract_address(), &payout_stroops);

        let policy = Policy {
            policy_id: policy_id.clone(),
            shipment_id,
            insurer,
            beneficiary,
            premium_stroops,
            payout_stroops,
            min_breach_duration_seconds,
            status: PolicyStatus::Created,
            created_at: env.ledger().timestamp(),
            paid_out_at: None,
            triggering_breach_id: None,
        };

        env.storage()
            .persistent()
            .set(&DataKey::Policy(policy_id.clone()), &policy);
        env.events()
            .publish((EVT_CREATED, policy_id), policy.clone());
        policy
    }

    /// Pay the premium and activate coverage.
    ///
    /// The shipper (or any party) transfers `premium_stroops` to this contract.
    /// The policy moves to `Active`.
    pub fn pay_premium(env: Env, policy_id: BytesN<32>, payer: Address) -> Policy {
        payer.require_auth();

        let mut policy = Self::get_policy_internal(&env, &policy_id);
        if policy.status != PolicyStatus::Created {
            panic!("policy is not in Created status");
        }

        let usdc: Address = env
            .storage()
            .persistent()
            .get(&DataKey::UsdcToken)
            .expect("not initialised");
        let token_client = token::Client::new(&env, &usdc);
        token_client.transfer(
            &payer,
            &env.current_contract_address(),
            &policy.premium_stroops,
        );

        policy.status = PolicyStatus::Active;
        env.storage()
            .persistent()
            .set(&DataKey::Policy(policy_id.clone()), &policy);
        env.events()
            .publish((EVT_ACTIVE, policy_id), policy.clone());
        policy
    }

    /// Trigger a parametric payout.
    ///
    /// Anyone may call this once a qualifying breach is actionable
    /// (confirmed or past the dispute window). The contract verifies:
    ///   1. The policy is `Active`.
    ///   2. The breach belongs to this policy's shipment.
    ///   3. The breach duration meets the policy's minimum threshold.
    ///
    /// On success, `payout_stroops` transfers to the beneficiary and
    /// `premium_stroops` transfers to the insurer.
    pub fn trigger_payout(
        env: Env,
        policy_id: BytesN<32>,
        breach_id: BytesN<32>,
        // BreachOracle contract address — passed in so the vault is not hard-coded
        breach_oracle: Address,
    ) -> Policy {
        let mut policy = Self::get_policy_internal(&env, &policy_id);

        if policy.status != PolicyStatus::Active {
            panic!("policy is not Active");
        }

        // Cross-contract call to BreachOracle to get breach details
        let oracle_client = breach_oracle::BreachOracleClient::new(&env, &breach_oracle);

        // Verify the breach is actionable (confirmed or past dispute window)
        let actionable = oracle_client.is_breach_actionable(&breach_id);
        if !actionable {
            panic!("breach is not yet actionable");
        }

        let breach = oracle_client.get_breach(&breach_id);

        if breach.shipment_id != policy.shipment_id {
            panic!("breach does not belong to this policy's shipment");
        }

        if breach.duration_seconds < policy.min_breach_duration_seconds {
            panic!("breach duration below policy threshold");
        }

        let usdc: Address = env
            .storage()
            .persistent()
            .get(&DataKey::UsdcToken)
            .expect("not initialised");
        let token_client = token::Client::new(&env, &usdc);

        // Pay out to beneficiary
        token_client.transfer(
            &env.current_contract_address(),
            &policy.beneficiary,
            &policy.payout_stroops,
        );

        // Return premium to insurer
        token_client.transfer(
            &env.current_contract_address(),
            &policy.insurer,
            &policy.premium_stroops,
        );

        policy.status = PolicyStatus::PaidOut;
        policy.paid_out_at = Some(env.ledger().timestamp());
        policy.triggering_breach_id = Some(breach_id.clone());

        env.storage()
            .persistent()
            .set(&DataKey::Policy(policy_id.clone()), &policy);
        env.events()
            .publish((EVT_PAYOUT, policy_id), breach_id);
        policy
    }

    /// Expire a policy after successful delivery with no breach.
    ///
    /// Returns `payout_stroops + premium_stroops` to the insurer.
    /// Only the admin (backend) may call this, after the shipment is delivered.
    pub fn expire_policy(env: Env, policy_id: BytesN<32>) -> Policy {
        Self::require_admin(&env);

        let mut policy = Self::get_policy_internal(&env, &policy_id);
        if policy.status != PolicyStatus::Active {
            panic!("policy is not Active");
        }

        let usdc: Address = env
            .storage()
            .persistent()
            .get(&DataKey::UsdcToken)
            .expect("not initialised");
        let token_client = token::Client::new(&env, &usdc);

        let total = policy.payout_stroops + policy.premium_stroops;
        token_client.transfer(&env.current_contract_address(), &policy.insurer, &total);

        policy.status = PolicyStatus::Expired;
        env.storage()
            .persistent()
            .set(&DataKey::Policy(policy_id.clone()), &policy);
        env.events()
            .publish((EVT_EXPIRED, policy_id), policy.clone());
        policy
    }

    // ── Queries ───────────────────────────────────────────────────────────────

    pub fn get_policy(env: Env, policy_id: BytesN<32>) -> Policy {
        Self::get_policy_internal(&env, &policy_id)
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

    fn get_policy_internal(env: &Env, policy_id: &BytesN<32>) -> Policy {
        env.storage()
            .persistent()
            .get(&DataKey::Policy(policy_id.clone()))
            .expect("policy not found")
    }
}

// ── Tests ─────────────────────────────────────────────────────────────────────

#[cfg(test)]
mod tests {
    use super::*;
    use soroban_sdk::{
        testutils::{Address as _, Ledger},
        token::Client as TokenClient,
        token::StellarAssetClient,
        Address, BytesN, Env,
    };

    fn id(env: &Env, seed: u8) -> BytesN<32> {
        BytesN::from_array(env, &[seed; 32])
    }

    fn setup(env: &Env) -> (Address, Address, Address) {
        let admin = Address::generate(env);
        let token_admin = Address::generate(env);
        let token_id = env.register_stellar_asset_contract_v2(token_admin.clone());
        let usdc = token_id.address();

        let contract_id = env.register_contract(None, InsuranceVault);
        let client = InsuranceVaultClient::new(env, &contract_id);
        client.init(&admin, &usdc);

        (contract_id, admin, usdc)
    }

    #[test]
    fn test_create_policy_and_pay_premium() {
        let env = Env::default();
        env.mock_all_auths();

        let (contract_id, admin, usdc) = setup(&env);
        let client = InsuranceVaultClient::new(&env, &contract_id);

        let insurer = Address::generate(&env);
        let beneficiary = Address::generate(&env);

        // Mint USDC to insurer
        let sac = StellarAssetClient::new(&env, &usdc);
        sac.mint(&insurer, &1_000_000_000i128);

        let policy = client.create_policy(
            &id(&env, 1),
            &id(&env, 2),
            &insurer,
            &beneficiary,
            &10_000_000i128,  // 1 USDC premium
            &100_000_000i128, // 10 USDC payout
            &3600u32,
        );

        assert_eq!(policy.status, PolicyStatus::Created);

        // Shipper pays premium
        let shipper = Address::generate(&env);
        sac.mint(&shipper, &10_000_000i128);
        let active = client.pay_premium(&id(&env, 1), &shipper);
        assert_eq!(active.status, PolicyStatus::Active);
    }

    #[test]
    fn test_expire_policy() {
        let env = Env::default();
        env.mock_all_auths();

        let (contract_id, _admin, usdc) = setup(&env);
        let client = InsuranceVaultClient::new(&env, &contract_id);

        let insurer = Address::generate(&env);
        let beneficiary = Address::generate(&env);
        let sac = StellarAssetClient::new(&env, &usdc);
        sac.mint(&insurer, &200_000_000i128);

        client.create_policy(
            &id(&env, 10),
            &id(&env, 11),
            &insurer,
            &beneficiary,
            &10_000_000i128,
            &100_000_000i128,
            &3600u32,
        );

        let shipper = Address::generate(&env);
        sac.mint(&shipper, &10_000_000i128);
        client.pay_premium(&id(&env, 10), &shipper);

        let expired = client.expire_policy(&id(&env, 10));
        assert_eq!(expired.status, PolicyStatus::Expired);
    }
}
