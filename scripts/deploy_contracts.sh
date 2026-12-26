#!/usr/bin/env bash
# =============================================================================
# deploy_contracts.sh
# Deploy all five FrostLedger Soroban contracts to Stellar testnet.
#
# Prerequisites:
#   - stellar CLI installed (stellar --version ≥ 0.9.0)
#   - DEPLOYER_SECRET env var set to the deployer's Stellar secret key
#   - Rust toolchain with wasm32-unknown-unknown target
#   - soroban-cli installed
#
# Usage:
#   DEPLOYER_SECRET=S... ./scripts/deploy_contracts.sh [--network testnet|mainnet]
#
# The script writes contract addresses to .env.contracts (gitignored).
# =============================================================================

set -euo pipefail

NETWORK="${1:-testnet}"
HORIZON_URL="https://horizon-testnet.stellar.org"
RPC_URL="https://soroban-testnet.stellar.org"
NETWORK_PASSPHRASE="Test SDF Network ; September 2015"

if [[ "$NETWORK" == "mainnet" ]]; then
  HORIZON_URL="https://horizon.stellar.org"
  RPC_URL="https://soroban-mainnet.stellar.org"
  NETWORK_PASSPHRASE="Public Global Stellar Network ; September 2015"
fi

SOURCE_ACCOUNT="${DEPLOYER_IDENTITY:-${DEPLOYER_SECRET:-}}"
if [[ -z "$SOURCE_ACCOUNT" ]]; then
  echo "ERROR: Set DEPLOYER_IDENTITY (stellar keys alias) or DEPLOYER_SECRET."
  exit 1
fi

echo "=== FrostLedger Contract Deployment ==="
echo "Network: $NETWORK"
echo ""

# ── Build all contracts ───────────────────────────────────────────────────────

TARGET="wasm32v1-none"
echo "Building contracts ($TARGET)..."
cargo build --release --target "$TARGET" 2>&1 | tail -5

WASM_DIR="target/$TARGET/release"

# ── Helper: deploy one contract ───────────────────────────────────────────────

deploy_contract() {
  local name="$1"
  local wasm_file="$2"
  echo "" >&2
  echo "Deploying $name..." >&2
  local contract_id
  contract_id=$(stellar contract deploy \
    --wasm "$wasm_file" \
    --source-account "$SOURCE_ACCOUNT" \
    --network "$NETWORK" \
    2>&1 | tr -d '\r' | grep -oE 'C[A-Z0-9]{55}' | tail -1 || true)

  if [[ -z "$contract_id" ]]; then
    echo "ERROR: Failed to deploy $name" >&2
    exit 1
  fi

  echo "$name deployed: $contract_id" >&2
  echo "$contract_id"
}

# ── Deploy ────────────────────────────────────────────────────────────────────

SHIPMENT_REGISTRY_ID=$(deploy_contract "ShipmentRegistry" \
  "$WASM_DIR/shipment_registry.wasm")

CUSTODY_LEDGER_ID=$(deploy_contract "CustodyLedger" \
  "$WASM_DIR/custody_ledger.wasm")

CONDITION_PASSPORT_ID=$(deploy_contract "ConditionPassport" \
  "$WASM_DIR/condition_passport.wasm")

BREACH_ORACLE_ID=$(deploy_contract "BreachOracle" \
  "$WASM_DIR/breach_oracle.wasm")

INSURANCE_VAULT_ID=$(deploy_contract "InsuranceVault" \
  "$WASM_DIR/insurance_vault.wasm")

# ── Initialise contracts ──────────────────────────────────────────────────────

DEPLOYER_PUBLIC=$(stellar keys public-key "$SOURCE_ACCOUNT")

echo ""
echo "Initialising contracts as $DEPLOYER_PUBLIC..."

stellar contract invoke --id "$SHIPMENT_REGISTRY_ID" \
  --source-account "$SOURCE_ACCOUNT" --network "$NETWORK" \
  --rpc-url "$RPC_URL" --network-passphrase "$NETWORK_PASSPHRASE" \
  -- init --admin "$DEPLOYER_PUBLIC"

stellar contract invoke --id "$CUSTODY_LEDGER_ID" \
  --source-account "$SOURCE_ACCOUNT" --network "$NETWORK" \
  --rpc-url "$RPC_URL" --network-passphrase "$NETWORK_PASSPHRASE" \
  -- init --admin "$DEPLOYER_PUBLIC"

stellar contract invoke --id "$CONDITION_PASSPORT_ID" \
  --source-account "$SOURCE_ACCOUNT" --network "$NETWORK" \
  --rpc-url "$RPC_URL" --network-passphrase "$NETWORK_PASSPHRASE" \
  -- init --admin "$DEPLOYER_PUBLIC"

stellar contract invoke --id "$BREACH_ORACLE_ID" \
  --source-account "$SOURCE_ACCOUNT" --network "$NETWORK" \
  --rpc-url "$RPC_URL" --network-passphrase "$NETWORK_PASSPHRASE" \
  -- init --admin "$DEPLOYER_PUBLIC" --dispute_window_seconds 86400

stellar contract invoke --id "$INSURANCE_VAULT_ID" \
  --source-account "$SOURCE_ACCOUNT" --network "$NETWORK" \
  --rpc-url "$RPC_URL" --network-passphrase "$NETWORK_PASSPHRASE" \
  -- init --admin "$DEPLOYER_PUBLIC" --usdc_token "CBIELTK6YBZJU5UP2WWQEUCYKLPU6AUNZ2BQ4WWFEIE3USCIHMXQDAMA" --breach_oracle "$BREACH_ORACLE_ID"

echo ""
echo "Wiring cross-contract integrations..."

stellar contract invoke --id "$SHIPMENT_REGISTRY_ID" \
  --source-account "$SOURCE_ACCOUNT" --network "$NETWORK" \
  --rpc-url "$RPC_URL" --network-passphrase "$NETWORK_PASSPHRASE" \
  -- set_integrations --custody_ledger "$CUSTODY_LEDGER_ID" --breach_oracle "$BREACH_ORACLE_ID"

stellar contract invoke --id "$CUSTODY_LEDGER_ID" \
  --source-account "$SOURCE_ACCOUNT" --network "$NETWORK" \
  --rpc-url "$RPC_URL" --network-passphrase "$NETWORK_PASSPHRASE" \
  -- set_shipment_registry --shipment_registry "$SHIPMENT_REGISTRY_ID"

stellar contract invoke --id "$BREACH_ORACLE_ID" \
  --source-account "$SOURCE_ACCOUNT" --network "$NETWORK" \
  --rpc-url "$RPC_URL" --network-passphrase "$NETWORK_PASSPHRASE" \
  -- set_shipment_registry --shipment_registry "$SHIPMENT_REGISTRY_ID"

stellar contract invoke --id "$INSURANCE_VAULT_ID" \
  --source-account "$SOURCE_ACCOUNT" --network "$NETWORK" \
  --rpc-url "$RPC_URL" --network-passphrase "$NETWORK_PASSPHRASE" \
  -- set_shipment_registry --shipment_registry "$SHIPMENT_REGISTRY_ID"

# ── Write addresses to .env.contracts ────────────────────────────────────────

cat > .env.contracts <<EOF
# Auto-generated by deploy_contracts.sh — do not commit
# Network: $NETWORK
SHIPMENT_REGISTRY_ID=$SHIPMENT_REGISTRY_ID
CUSTODY_LEDGER_ID=$CUSTODY_LEDGER_ID
CONDITION_PASSPORT_ID=$CONDITION_PASSPORT_ID
BREACH_ORACLE_ID=$BREACH_ORACLE_ID
INSURANCE_VAULT_ID=$INSURANCE_VAULT_ID
EOF

echo ""
echo "=== Deployment complete ==="
echo "Contract addresses saved to .env.contracts"
cat .env.contracts
