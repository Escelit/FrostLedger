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
    contract, contractclient, contractimpl, contracttype, symbol_short, token, Address, Bytes,
    BytesN, Env, Symbol,
};

// ── Cross-contract interface to BreachOracle ──────────────────────────────────

#[contracttype]
#[derive(Clone, PartialEq, Eq, Debug)]
pub enum OracleBreachType {
    TemperatureExcursion,
    HumidityExcursion,
    ShockEvent,
    CustodyGap,
    SensorTamper,
    MktExceeded,
}

#[contracttype]
#[derive(Clone, PartialEq, Eq, Debug)]
pub enum OracleBreachStatus {
    Reported,
    Disputed,
    Confirmed,
    Overturned,
}

#[contracttype]
#[derive(Clone, Debug)]
pub struct OracleBreachRecord {
    pub breach_id: BytesN<32>,
    pub shipment_id: BytesN<32>,
    pub leg_id: BytesN<32>,
    pub breach_type: OracleBreachType,
    pub duration_seconds: u32,
    pub max_deviation: i32,
    pub evidence_hash: BytesN<32>,
    pub reported_at: u64,
    pub status: OracleBreachStatus,
}

#[contractclient(name = "BreachOracleClient")]
pub trait BreachOracleInterface {
    fn is_breach_actionable(env: Env, breach_id: BytesN<32>) -> bool;
    fn get_breach(env: Env, breach_id: BytesN<32>) -> OracleBreachRecord;
}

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
}

// ── Cross-contract interface to Yield Adapter (Blend v2.1 / YLDS / Treasury) ─

#[contractclient(name = "YieldAdapterClient")]
pub trait YieldAdapterInterface {
    fn deposit(env: Env, from: Address, asset: Address, amount: i128);
    fn withdraw(env: Env, asset: Address, amount: i128, to: Address) -> i128;
}

// ── Cross-contract interface to Cross-Chain Bridge (CCTP / Axelar / LayerZero)

#[contractclient(name = "BridgeAdapterClient")]
pub trait BridgeAdapterInterface {
    fn bridge_transfer(
        env: Env,
        from: Address,
        asset: Address,
        amount: i128,
        destination_chain: Symbol,
        destination_address: Bytes,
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
    UsdcToken,
    BreachOracle,
    ShipmentRegistry,
    YieldAdapter,
    BridgeAdapter,
    Paused,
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
pub struct CreatePolicyParams {
    pub policy_id: BytesN<32>,
    pub shipment_id: BytesN<32>,
    pub insurer: Address,
    pub beneficiary: Address,
    pub asset: Address,
    pub premium_stroops: i128,
    pub payout_stroops: i128,
    pub min_breach_duration_seconds: u32,
    pub destination_chain: Option<Symbol>,
    pub destination_address: Option<Bytes>,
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
    /// SAC token address (USDC, EURC, PYUSD, USDT0, YLDS, etc.).
    pub asset: Address,
    /// Premium amount in asset stroops (1 USDC = 10_000_000 stroops).
    pub premium_stroops: i128,
    /// Payout amount in asset stroops.
    pub payout_stroops: i128,
    /// Only breaches lasting at least this many seconds trigger a payout.
    pub min_breach_duration_seconds: u32,
    pub status: PolicyStatus,
    pub created_at: u64,
    pub paid_out_at: Option<u64>,
    /// The BreachOracle breach_id that triggered the payout (if any).
    pub triggering_breach_id: Option<BytesN<32>>,
    /// Optional cross-chain payout target (e.g. CCTP / Axelar / LayerZero).
    pub destination_chain: Option<Symbol>,
    pub destination_address: Option<Bytes>,
}

// ── Events ────────────────────────────────────────────────────────────────────

const EVT_CREATED: Symbol = symbol_short!("CREATED");
const EVT_ACTIVE: Symbol = symbol_short!("ACTIVE");
const EVT_PAYOUT: Symbol = symbol_short!("PAYOUT");
const EVT_EXPIRED: Symbol = symbol_short!("EXPIRED");
const EVT_CANCEL: Symbol = symbol_short!("CANCEL");
const EVT_ORACLE: Symbol = symbol_short!("ORACLE");

// ── Contract ──────────────────────────────────────────────────────────────────

#[contract]
pub struct InsuranceVault;

#[contractimpl]
impl InsuranceVault {
    pub fn init(env: Env, admin: Address, usdc_token: Address, breach_oracle: Address) {
        if env.storage().persistent().has(&DataKey::Admin) {
            panic!("already initialised");
        }
        env.storage().persistent().set(&DataKey::Admin, &admin);
        env.storage().persistent().extend_ttl(&DataKey::Admin, TTL_THRESHOLD, TTL_EXTEND_TO);
        env.storage()
            .persistent()
            .set(&DataKey::UsdcToken, &usdc_token);
        env.storage().persistent().extend_ttl(&DataKey::UsdcToken, TTL_THRESHOLD, TTL_EXTEND_TO);
        env.storage()
            .persistent()
            .set(&DataKey::BreachOracle, &breach_oracle);
        env.storage().persistent().extend_ttl(&DataKey::BreachOracle, TTL_THRESHOLD, TTL_EXTEND_TO);
    }

    /// Link the ShipmentRegistry contract so `expire_policy` can verify
    /// delivery status permissionlessly on-chain.
    pub fn set_shipment_registry(env: Env, shipment_registry: Address) {
        Self::require_admin(&env);
        env.storage()
            .persistent()
            .set(&DataKey::ShipmentRegistry, &shipment_registry);
        env.storage()
            .persistent()
            .extend_ttl(&DataKey::ShipmentRegistry, TTL_THRESHOLD, TTL_EXTEND_TO);
    }

    /// Update the trusted BreachOracle contract address. Only admin may call this.
    pub fn set_breach_oracle(env: Env, breach_oracle: Address) {
        Self::require_admin(&env);
        env.storage()
            .persistent()
            .set(&DataKey::BreachOracle, &breach_oracle);
        env.events().publish((EVT_ORACLE,), breach_oracle);
    }

    /// Configure a Blend v2.1 / tokenized treasury yield adapter for idle collateral.
    pub fn set_yield_adapter(env: Env, adapter: Address) {
        Self::require_admin(&env);
        env.storage()
            .persistent()
            .set(&DataKey::YieldAdapter, &adapter);
        env.storage()
            .persistent()
            .extend_ttl(&DataKey::YieldAdapter, TTL_THRESHOLD, TTL_EXTEND_TO);
    }

    /// Configure a cross-chain bridge adapter (Circle CCTP / Axelar / LayerZero).
    pub fn set_bridge_adapter(env: Env, bridge: Address) {
        Self::require_admin(&env);
        env.storage()
            .persistent()
            .set(&DataKey::BridgeAdapter, &bridge);
        env.storage()
            .persistent()
            .extend_ttl(&DataKey::BridgeAdapter, TTL_THRESHOLD, TTL_EXTEND_TO);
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

    /// Create a policy funded in the default USDC token.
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
        let usdc: Address = env
            .storage()
            .persistent()
            .get(&DataKey::UsdcToken)
            .expect("not initialised");

        Self::create_policy_with_asset(
            env,
            CreatePolicyParams {
                policy_id,
                shipment_id,
                insurer,
                beneficiary,
                asset: usdc,
                premium_stroops,
                payout_stroops,
                min_breach_duration_seconds,
                destination_chain: None,
                destination_address: None,
            },
        )
    }

    /// Create a multi-currency policy (USDC, EURC, PYUSD, USDT0, YLDS, etc.)
    /// with optional cross-chain payout routing.
    pub fn create_policy_with_asset(env: Env, params: CreatePolicyParams) -> Policy {
        if Self::is_paused(env.clone()) {
            panic!("contract is paused");
        }
        params.insurer.require_auth();

        if env
            .storage()
            .persistent()
            .has(&DataKey::Policy(params.policy_id.clone()))
        {
            panic!("policy_id already exists");
        }

        if params.payout_stroops <= 0 || params.premium_stroops <= 0 {
            panic!("amounts must be positive");
        }

        let token_client = token::Client::new(&env, &params.asset);
        token_client.transfer(
            &params.insurer,
            &env.current_contract_address(),
            &params.payout_stroops,
        );

        if let Some(adapter) = env
            .storage()
            .persistent()
            .get::<DataKey, Address>(&DataKey::YieldAdapter)
        {
            token_client.transfer(
                &env.current_contract_address(),
                &adapter,
                &params.payout_stroops,
            );
            let yield_client = YieldAdapterClient::new(&env, &adapter);
            yield_client.deposit(
                &env.current_contract_address(),
                &params.asset,
                &params.payout_stroops,
            );
        }

        let policy = Policy {
            policy_id: params.policy_id.clone(),
            shipment_id: params.shipment_id,
            insurer: params.insurer,
            beneficiary: params.beneficiary,
            asset: params.asset,
            premium_stroops: params.premium_stroops,
            payout_stroops: params.payout_stroops,
            min_breach_duration_seconds: params.min_breach_duration_seconds,
            status: PolicyStatus::Created,
            created_at: env.ledger().timestamp(),
            paid_out_at: None,
            triggering_breach_id: None,
            destination_chain: params.destination_chain,
            destination_address: params.destination_address,
        };

        let p_key = DataKey::Policy(params.policy_id.clone());
        env.storage().persistent().set(&p_key, &policy);
        env.storage().persistent().extend_ttl(&p_key, TTL_THRESHOLD, TTL_EXTEND_TO);
        env.events()
            .publish((EVT_CREATED, params.policy_id), policy.clone());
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

        let token_client = token::Client::new(&env, &policy.asset);
        token_client.transfer(
            &payer,
            &env.current_contract_address(),
            &policy.premium_stroops,
        );

        policy.status = PolicyStatus::Active;
        let p_key = DataKey::Policy(policy_id.clone());
        env.storage().persistent().set(&p_key, &policy);
        env.storage().persistent().extend_ttl(&p_key, TTL_THRESHOLD, TTL_EXTEND_TO);
        env.events()
            .publish((EVT_ACTIVE, policy_id), policy.clone());
        policy
    }

    /// Trigger a parametric payout.
    ///
    /// Anyone may call this once a qualifying breach is actionable
    /// (confirmed or past the dispute window). The contract queries the
    /// trusted `BreachOracle` configured on this vault and verifies:
    ///   1. The policy is `Active`.
    ///   2. The breach belongs to this policy's shipment.
    ///   3. The breach duration meets the policy's minimum threshold.
    ///
    /// On success, `payout_stroops` transfers to the beneficiary and
    /// `premium_stroops` transfers to the insurer.
    pub fn trigger_payout(env: Env, policy_id: BytesN<32>, breach_id: BytesN<32>) -> Policy {
        let mut policy = Self::get_policy_internal(&env, &policy_id);

        if policy.status != PolicyStatus::Active {
            panic!("policy is not Active");
        }

        let breach_oracle: Address = env
            .storage()
            .persistent()
            .get(&DataKey::BreachOracle)
            .expect("breach oracle not configured");

        // Cross-contract call to trusted BreachOracle
        let oracle_client = BreachOracleClient::new(&env, &breach_oracle);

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

        let token_client = token::Client::new(&env, &policy.asset);

        // Withdraw principal + yield from Blend/treasury adapter if configured
        let yield_earned = Self::withdraw_from_yield_if_configured(
            &env,
            &policy.asset,
            policy.payout_stroops,
        );

        // Pay out to beneficiary (cross-chain via CCTP/Axelar/LayerZero or local SAC)
        if let (Some(dest_chain), Some(dest_addr)) = (
            policy.destination_chain.clone(),
            policy.destination_address.clone(),
        ) {
            let bridge: Address = env
                .storage()
                .persistent()
                .get(&DataKey::BridgeAdapter)
                .expect("bridge adapter not configured");
            token_client.transfer(
                &env.current_contract_address(),
                &bridge,
                &policy.payout_stroops,
            );
            let bridge_client = BridgeAdapterClient::new(&env, &bridge);
            bridge_client.bridge_transfer(
                &env.current_contract_address(),
                &policy.asset,
                &policy.payout_stroops,
                &dest_chain,
                &dest_addr,
            );
        } else {
            token_client.transfer(
                &env.current_contract_address(),
                &policy.beneficiary,
                &policy.payout_stroops,
            );
        }

        // Return premium + any accrued yield to insurer
        let insurer_amount = policy.premium_stroops + yield_earned;
        token_client.transfer(
            &env.current_contract_address(),
            &policy.insurer,
            &insurer_amount,
        );

        policy.status = PolicyStatus::PaidOut;
        policy.paid_out_at = Some(env.ledger().timestamp());
        policy.triggering_breach_id = Some(breach_id.clone());

        let p_key = DataKey::Policy(policy_id.clone());
        env.storage().persistent().set(&p_key, &policy);
        env.storage().persistent().extend_ttl(&p_key, TTL_THRESHOLD, TTL_EXTEND_TO);
        env.events()
            .publish((EVT_PAYOUT, policy_id), breach_id);
        policy
    }

    /// Expire a policy after successful delivery with no breach.
    ///
    /// Returns `payout_stroops + premium_stroops + yield` to the insurer.
    /// When `ShipmentRegistry` is configured, anyone may call this once the
    /// shipment is `Delivered` with `breach_count == 0` (permissionless).
    /// Otherwise falls back to admin-only.
    pub fn expire_policy(env: Env, policy_id: BytesN<32>) -> Policy {
        let mut policy = Self::get_policy_internal(&env, &policy_id);
        if policy.status != PolicyStatus::Active {
            panic!("policy is not Active");
        }

        if let Some(registry) = env
            .storage()
            .persistent()
            .get::<DataKey, Address>(&DataKey::ShipmentRegistry)
        {
            let client = ShipmentRegistryClient::new(&env, &registry);
            let shipment = client.get_shipment(&policy.shipment_id);
            if shipment.status != RegistryShipmentStatus::Delivered {
                panic!("shipment is not Delivered");
            }
            if shipment.breach_count > 0 {
                panic!("shipment has recorded breaches");
            }
        } else {
            Self::require_admin(&env);
        }

        let yield_earned = Self::withdraw_from_yield_if_configured(
            &env,
            &policy.asset,
            policy.payout_stroops,
        );

        let token_client = token::Client::new(&env, &policy.asset);
        let total = policy.payout_stroops + policy.premium_stroops + yield_earned;
        token_client.transfer(&env.current_contract_address(), &policy.insurer, &total);

        policy.status = PolicyStatus::Expired;
        let p_key = DataKey::Policy(policy_id.clone());
        env.storage().persistent().set(&p_key, &policy);
        env.storage().persistent().extend_ttl(&p_key, TTL_THRESHOLD, TTL_EXTEND_TO);
        env.events()
            .publish((EVT_EXPIRED, policy_id), policy.clone());
        policy
    }

    /// Cancel an unfunded/unactivated policy before premium payment.
    ///
    /// Only the insurer may cancel, and only while in `Created` status.
    /// Returns `payout_stroops + yield` to the insurer.
    pub fn cancel_policy(env: Env, policy_id: BytesN<32>) -> Policy {
        let mut policy = Self::get_policy_internal(&env, &policy_id);
        policy.insurer.require_auth();

        if policy.status != PolicyStatus::Created {
            panic!("policy is not in Created status");
        }

        let yield_earned = Self::withdraw_from_yield_if_configured(
            &env,
            &policy.asset,
            policy.payout_stroops,
        );

        let token_client = token::Client::new(&env, &policy.asset);
        let refund = policy.payout_stroops + yield_earned;
        token_client.transfer(
            &env.current_contract_address(),
            &policy.insurer,
            &refund,
        );

        policy.status = PolicyStatus::Cancelled;
        let p_key = DataKey::Policy(policy_id.clone());
        env.storage().persistent().set(&p_key, &policy);
        env.storage().persistent().extend_ttl(&p_key, TTL_THRESHOLD, TTL_EXTEND_TO);
        env.events()
            .publish((EVT_CANCEL, policy_id), policy.clone());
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
        env.storage().persistent().extend_ttl(&DataKey::Admin, TTL_THRESHOLD, TTL_EXTEND_TO);
    }

    fn get_policy_internal(env: &Env, policy_id: &BytesN<32>) -> Policy {
        env.storage()
            .persistent()
            .get(&DataKey::Policy(policy_id.clone()))
            .expect("policy not found")
    }

    fn withdraw_from_yield_if_configured(env: &Env, asset: &Address, principal: i128) -> i128 {
        if let Some(adapter) = env
            .storage()
            .persistent()
            .get::<DataKey, Address>(&DataKey::YieldAdapter)
        {
            let yield_client = YieldAdapterClient::new(env, &adapter);
            let returned = yield_client.withdraw(asset, &principal, &env.current_contract_address());
            if returned > principal {
                returned - principal
            } else {
                0
            }
        } else {
            0
        }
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

    fn setup(env: &Env) -> (Address, Address, Address, Address) {
        let admin = Address::generate(env);
        let token_admin = Address::generate(env);
        let token_id = env.register_stellar_asset_contract_v2(token_admin.clone());
        let usdc = token_id.address();

        let oracle_id = env.register(breach_oracle::BreachOracle, ());
        let oracle_client = breach_oracle::BreachOracleClient::new(env, &oracle_id);
        oracle_client.init(&admin, &86400u32);

        let contract_id = env.register(InsuranceVault, ());
        let client = InsuranceVaultClient::new(env, &contract_id);
        client.init(&admin, &usdc, &oracle_id);

        (contract_id, admin, usdc, oracle_id)
    }

    #[test]
    fn test_create_policy_and_pay_premium() {
        let env = Env::default();
        env.mock_all_auths();

        let (contract_id, _admin, usdc, _oracle_id) = setup(&env);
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

        let (contract_id, _admin, usdc, _oracle_id) = setup(&env);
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

    #[test]
    fn test_trigger_payout_after_dispute_window() {
        let env = Env::default();
        env.mock_all_auths();

        let (contract_id, _admin, usdc, oracle_id) = setup(&env);
        let client = InsuranceVaultClient::new(&env, &contract_id);
        let oracle_client = breach_oracle::BreachOracleClient::new(&env, &oracle_id);
        let token_client = TokenClient::new(&env, &usdc);

        let insurer = Address::generate(&env);
        let beneficiary = Address::generate(&env);
        let shipper = Address::generate(&env);
        let sac = StellarAssetClient::new(&env, &usdc);
        sac.mint(&insurer, &100_000_000i128);
        sac.mint(&shipper, &10_000_000i128);

        let policy_id = id(&env, 20);
        let shipment_id = id(&env, 21);
        let breach_id = id(&env, 22);

        client.create_policy(
            &policy_id,
            &shipment_id,
            &insurer,
            &beneficiary,
            &10_000_000i128,
            &100_000_000i128,
            &1800u32,
        );
        client.pay_premium(&policy_id, &shipper);

        oracle_client.report_breach(
            &breach_id,
            &shipment_id,
            &id(&env, 23),
            &breach_oracle::BreachType::TemperatureExcursion,
            &3600u32,
            &45i32,
            &id(&env, 24),
        );

        // Advance past 86400s dispute window
        env.ledger().with_mut(|l| {
            l.timestamp += 86401;
        });

        let paid = client.trigger_payout(&policy_id, &breach_id);
        assert_eq!(paid.status, PolicyStatus::PaidOut);
        assert_eq!(paid.triggering_breach_id, Some(breach_id));
        assert_eq!(token_client.balance(&beneficiary), 100_000_000i128);
        assert_eq!(token_client.balance(&insurer), 10_000_000i128);
    }

    #[test]
    #[should_panic(expected = "breach is not yet actionable")]
    fn test_trigger_payout_rejects_unactionable_breach() {
        let env = Env::default();
        env.mock_all_auths();

        let (contract_id, _admin, usdc, oracle_id) = setup(&env);
        let client = InsuranceVaultClient::new(&env, &contract_id);
        let oracle_client = breach_oracle::BreachOracleClient::new(&env, &oracle_id);

        let insurer = Address::generate(&env);
        let beneficiary = Address::generate(&env);
        let shipper = Address::generate(&env);
        let sac = StellarAssetClient::new(&env, &usdc);
        sac.mint(&insurer, &100_000_000i128);
        sac.mint(&shipper, &10_000_000i128);

        let policy_id = id(&env, 30);
        let shipment_id = id(&env, 31);
        let breach_id = id(&env, 32);

        client.create_policy(
            &policy_id,
            &shipment_id,
            &insurer,
            &beneficiary,
            &10_000_000i128,
            &100_000_000i128,
            &1800u32,
        );
        client.pay_premium(&policy_id, &shipper);

        oracle_client.report_breach(
            &breach_id,
            &shipment_id,
            &id(&env, 33),
            &breach_oracle::BreachType::TemperatureExcursion,
            &3600u32,
            &45i32,
            &id(&env, 34),
        );

        // Still inside dispute window -> must panic
        client.trigger_payout(&policy_id, &breach_id);
    }

    #[test]
    fn test_cancel_policy_refunds_insurer() {
        let env = Env::default();
        env.mock_all_auths();

        let (contract_id, _admin, usdc, _oracle_id) = setup(&env);
        let client = InsuranceVaultClient::new(&env, &contract_id);
        let token_client = TokenClient::new(&env, &usdc);

        let insurer = Address::generate(&env);
        let beneficiary = Address::generate(&env);
        let sac = StellarAssetClient::new(&env, &usdc);
        sac.mint(&insurer, &100_000_000i128);

        let policy_id = id(&env, 40);
        client.create_policy(
            &policy_id,
            &id(&env, 41),
            &insurer,
            &beneficiary,
            &10_000_000i128,
            &100_000_000i128,
            &1800u32,
        );
        assert_eq!(token_client.balance(&insurer), 0);

        let cancelled = client.cancel_policy(&policy_id);
        assert_eq!(cancelled.status, PolicyStatus::Cancelled);
        assert_eq!(token_client.balance(&insurer), 100_000_000i128);
    }

    #[test]
    fn test_cross_contract_custody_and_permissionless_expire() {
        let env = Env::default();
        env.mock_all_auths();

        let (vault_id, admin, usdc, oracle_id) = setup(&env);
        let vault_client = InsuranceVaultClient::new(&env, &vault_id);
        let token_client = TokenClient::new(&env, &usdc);

        let registry_id = env.register(shipment_registry::ShipmentRegistry, ());
        let registry_client = shipment_registry::ShipmentRegistryClient::new(&env, &registry_id);
        registry_client.init(&admin);

        let custody_id = env.register(custody_ledger::CustodyLedger, ());
        let custody_client = custody_ledger::CustodyLedgerClient::new(&env, &custody_id);
        custody_client.init(&admin);

        // Wire cross-contract integrations
        registry_client.set_integrations(&custody_id, &oracle_id);
        custody_client.set_shipment_registry(&registry_id);
        vault_client.set_shipment_registry(&registry_id);

        let manufacturer = Address::generate(&env);
        let carrier = Address::generate(&env);
        let insurer = Address::generate(&env);
        let beneficiary = Address::generate(&env);

        let sac = StellarAssetClient::new(&env, &usdc);
        sac.mint(&insurer, &100_000_000i128);
        sac.mint(&manufacturer, &10_000_000i128);

        let shipment_id = id(&env, 70);
        registry_client.create_shipment(
            &shipment_id,
            &manufacturer,
            &id(&env, 71),
            &20,
            &80,
            &850,
        );

        let policy_id = id(&env, 72);
        vault_client.create_policy(
            &policy_id,
            &shipment_id,
            &insurer,
            &beneficiary,
            &10_000_000i128,
            &100_000_000i128,
            &1800u32,
        );
        vault_client.pay_premium(&policy_id, &manufacturer);

        // Custody handoff updates ShipmentRegistry custodian & status -> InTransit
        let handoff_id = id(&env, 73);
        custody_client.initiate_handoff(&handoff_id, &shipment_id, &manufacturer, &carrier, &id(&env, 74));
        custody_client.accept_handoff(&handoff_id);

        let state = registry_client.get_shipment(&shipment_id);
        assert_eq!(state.current_custodian, carrier);
        assert_eq!(state.status, shipment_registry::ShipmentStatus::InTransit);

        // Carrier delivers shipment; policy expires permissionlessly
        registry_client.deliver(&shipment_id);
        let expired = vault_client.expire_policy(&policy_id);
        assert_eq!(expired.status, PolicyStatus::Expired);
        assert_eq!(token_client.balance(&insurer), 110_000_000i128);
    }

    #[contract]
    pub struct MockYieldAdapter;

    #[contractimpl]
    impl MockYieldAdapter {
        pub fn deposit(_env: Env, _from: Address, _asset: Address, _amount: i128) {}

        pub fn withdraw(env: Env, asset: Address, amount: i128, to: Address) -> i128 {
            // Simulate 5% yield earned while shipment was in transit
            let total = amount + (amount / 20);
            let token_client = token::Client::new(&env, &asset);
            token_client.transfer(&env.current_contract_address(), &to, &total);
            total
        }
    }

    #[contract]
    pub struct MockBridgeAdapter;

    #[contractimpl]
    impl MockBridgeAdapter {
        pub fn bridge_transfer(
            _env: Env,
            _from: Address,
            _asset: Address,
            _amount: i128,
            _destination_chain: Symbol,
            _destination_address: Bytes,
        ) {
        }
    }

    #[test]
    fn test_multi_currency_policy_eurc() {
        let env = Env::default();
        env.mock_all_auths();

        let (vault_id, _admin, _usdc, _oracle_id) = setup(&env);
        let client = InsuranceVaultClient::new(&env, &vault_id);

        let eurc_admin = Address::generate(&env);
        let eurc = env.register_stellar_asset_contract_v2(eurc_admin).address();
        let eurc_sac = StellarAssetClient::new(&env, &eurc);
        let eurc_token = TokenClient::new(&env, &eurc);

        let insurer = Address::generate(&env);
        let shipper = Address::generate(&env);
        let beneficiary = Address::generate(&env);
        eurc_sac.mint(&insurer, &200_000_000i128);
        eurc_sac.mint(&shipper, &20_000_000i128);

        let policy_id = id(&env, 80);
        let policy = client.create_policy_with_asset(&CreatePolicyParams {
            policy_id: policy_id.clone(),
            shipment_id: id(&env, 81),
            insurer: insurer.clone(),
            beneficiary,
            asset: eurc.clone(),
            premium_stroops: 20_000_000i128,
            payout_stroops: 200_000_000i128,
            min_breach_duration_seconds: 1800,
            destination_chain: None,
            destination_address: None,
        });

        assert_eq!(policy.asset, eurc);
        let active = client.pay_premium(&policy_id, &shipper);
        assert_eq!(active.status, PolicyStatus::Active);
        assert_eq!(eurc_token.balance(&vault_id), 220_000_000i128);
    }

    #[test]
    fn test_yield_bearing_vault_credits_yield_to_insurer() {
        let env = Env::default();
        env.mock_all_auths();

        let (vault_id, admin, usdc, _oracle_id) = setup(&env);
        let client = InsuranceVaultClient::new(&env, &vault_id);
        let token_client = TokenClient::new(&env, &usdc);
        let sac = StellarAssetClient::new(&env, &usdc);

        let yield_id = env.register(MockYieldAdapter, ());
        // Seed yield adapter with 5% yield reserve
        sac.mint(&yield_id, &5_000_000i128);
        client.set_yield_adapter(&yield_id);

        let insurer = Address::generate(&env);
        let shipper = Address::generate(&env);
        let beneficiary = Address::generate(&env);
        sac.mint(&insurer, &100_000_000i128);
        sac.mint(&shipper, &10_000_000i128);

        let policy_id = id(&env, 82);
        client.create_policy(
            &policy_id,
            &id(&env, 83),
            &insurer,
            &beneficiary,
            &10_000_000i128,
            &100_000_000i128,
            &1800u32,
        );
        client.pay_premium(&policy_id, &shipper);

        // Expire policy as admin -> insurer gets 100M + 10M premium + 5M yield = 115M
        let _ = admin;
        let expired = client.expire_policy(&policy_id);
        assert_eq!(expired.status, PolicyStatus::Expired);
        assert_eq!(token_client.balance(&insurer), 115_000_000i128);
    }

    #[test]
    fn test_cross_chain_bridge_payout() {
        let env = Env::default();
        env.mock_all_auths();

        let (vault_id, _admin, usdc, oracle_id) = setup(&env);
        let client = InsuranceVaultClient::new(&env, &vault_id);
        let oracle_client = breach_oracle::BreachOracleClient::new(&env, &oracle_id);
        let token_client = TokenClient::new(&env, &usdc);
        let sac = StellarAssetClient::new(&env, &usdc);

        let bridge_id = env.register(MockBridgeAdapter, ());
        client.set_bridge_adapter(&bridge_id);

        let insurer = Address::generate(&env);
        let shipper = Address::generate(&env);
        let beneficiary = Address::generate(&env);
        sac.mint(&insurer, &100_000_000i128);
        sac.mint(&shipper, &10_000_000i128);

        let policy_id = id(&env, 84);
        let shipment_id = id(&env, 85);
        client.create_policy_with_asset(&CreatePolicyParams {
            policy_id: policy_id.clone(),
            shipment_id: shipment_id.clone(),
            insurer: insurer.clone(),
            beneficiary: beneficiary.clone(),
            asset: usdc,
            premium_stroops: 10_000_000i128,
            payout_stroops: 100_000_000i128,
            min_breach_duration_seconds: 1800,
            destination_chain: Some(symbol_short!("BASE")),
            destination_address: Some(Bytes::from_slice(&env, &[0xAB; 20])),
        });
        client.pay_premium(&policy_id, &shipper);

        let breach_id = id(&env, 86);
        oracle_client.report_breach(
            &breach_id,
            &shipment_id,
            &id(&env, 87),
            &breach_oracle::BreachType::TemperatureExcursion,
            &3600u32,
            &40i32,
            &id(&env, 88),
        );
        env.ledger().with_mut(|l| l.timestamp += 86401);

        let paid = client.trigger_payout(&policy_id, &breach_id);
        assert_eq!(paid.status, PolicyStatus::PaidOut);
        assert_eq!(token_client.balance(&bridge_id), 100_000_000i128);
        assert_eq!(token_client.balance(&beneficiary), 0);
    }

    #[test]
    #[should_panic(expected = "contract is paused")]
    fn test_paused_vault_blocks_creation() {
        let env = Env::default();
        env.mock_all_auths();

        let (vault_id, _admin, _usdc, _oracle_id) = setup(&env);
        let client = InsuranceVaultClient::new(&env, &vault_id);
        client.set_paused(&true);

        client.create_policy(
            &id(&env, 89),
            &id(&env, 90),
            &Address::generate(&env),
            &Address::generate(&env),
            &10_000_000i128,
            &100_000_000i128,
            &1800u32,
        );
    }
}
