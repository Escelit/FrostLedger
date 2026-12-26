# Contract Reference

All five contracts are in `contracts/` and target **Soroban SDK 22.0.0** (`wasm32v1-none`).
Each contract manages persistent storage TTL (`extend_ttl`) and supports emergency pausing (`set_paused` / `is_paused`).

## Live Stellar Testnet Deployment

| Contract | Testnet Contract ID |
|----------|---------------------|
| `ShipmentRegistry` | `CAKJBN5XOZZCIJ6YVEWFFRIQ3Y3SCMEL5YYVAXIQJF3X7MKXPSADMPLO` |
| `CustodyLedger` | `CAVNSWPESRXYKYWI4JKG63LXOP2CMIM2N2KVVBUCOBPXVK4Y6LY6H4U4` |
| `ConditionPassport` | `CDK4BCD4YUXL45RCCYWLHMCJNJMHNWOFGHXDQFBY7X32ANYV5XEBSQFP` |
| `BreachOracle` | `CCX5HHCUHFJIN7P637XME426OQVON7TA7BS27Y7WPDKBTCUBXWWSQ33N` |
| `InsuranceVault` | `CAUAHMJCF7G7CJ2Y2KG4AAR56ASI7NGNLRIFBR3PSGZ5ZYFYT6LAISEM` |

---

## ShipmentRegistry

**Purpose**: The authoritative registry of all shipments. Every other contract references shipments by `shipment_id`.

| Function | Auth | Description |
|----------|------|-------------|
| `init(admin)` | — | One-time initialisation. Sets admin address. |
| `set_integrations(custody_ledger, breach_oracle)` | admin | Authorizes `CustodyLedger` and `BreachOracle` for direct cross-contract state updates. |
| `set_paused(paused)` / `is_paused()` | admin / — | Pause or query pause state (`create_shipment` blocked when paused). |
| `create_shipment(shipment_id, manufacturer, product_hash, temp_min_decidegrees, temp_max_decidegrees, humidity_max_decidegrees)` | `manufacturer` | Register a new shipment. `shipment_id` must be unique. Temperature in tenths of °C. |
| `update_custodian(shipment_id, new_custodian, new_status)` | `CustodyLedger` or admin | Updates custodian and status after a handoff. |
| `record_breach(shipment_id)` | `BreachOracle` or admin | Increments breach counter and sets status to `Breached`. |
| `deliver(shipment_id)` | current custodian | Mark shipment `Delivered`. |
| `recall(shipment_id)` | manufacturer | Recall shipment regardless of condition. |
| `get_shipment(shipment_id)` | — | Returns full `ShipmentState`. |
| `shipment_count()` | — | Total shipments ever registered. |

**ShipmentStatus enum**: `Registered` → `InTransit` → `Delivered` / `Breached` / `Recalled`

---

## CustodyLedger

**Purpose**: Records custody handoffs between parties using a two-step accept protocol, with optional delegated 3PL scanner session keys.

| Function | Auth | Description |
|----------|------|-------------|
| `init(admin)` | — | One-time initialisation. |
| `set_shipment_registry(shipment_registry)` | admin | Links `ShipmentRegistry` to validate `from == current_custodian` and sync custody on acceptance. |
| `set_paused(paused)` / `is_paused()` | admin / — | Pause or query pause state. |
| `grant_delegate(principal, delegate, expires_at)` | `principal` | Grants delegated handoff-acceptance authority until `expires_at`. |
| `revoke_delegate(principal, delegate)` | `principal` | Revokes a delegate. |
| `initiate_handoff(handoff_id, shipment_id, from, to, condition_root)` | `from` | Start a handoff. `condition_root` = Merkle root of readings during this leg. |
| `accept_handoff(handoff_id)` | `to` | Accept custody and sync `ShipmentRegistry` (`InTransit`). |
| `accept_handoff_as_delegate(handoff_id, delegate)` | `delegate` | Accept custody on behalf of `to` using an active delegation. |
| `reject_handoff(handoff_id)` | `to` | Reject. Custody stays with `from`. |
| `expire_handoff(handoff_id)` | admin | Mark a never-accepted handoff as expired (custody gap). |
| `get_handoff(handoff_id)` | — | Returns `Handoff` struct. |
| `get_shipment_handoffs(shipment_id)` | — | Returns all handoff IDs for a shipment in order. |

**HandoffStatus**: `Pending` → `Accepted` / `Rejected` / `Expired`

---

## ConditionPassport

**Purpose**: The cryptographic commitment layer. Stores Merkle roots of sensor reading batches and verifies individual reading inclusion proofs on-chain.

| Function | Auth | Description |
|----------|------|-------------|
| `init(admin)` | — | One-time initialisation. |
| `set_zk_verifier(verifier)` | admin | Configures the Noir / RISC Zero `ZkVerifierInterface` contract. |
| `grant_session_key(delegate, expires_at)` | admin | Authorizes a scoped edge-gateway session key for `commit_batch_with_session`. |
| `revoke_session_key(delegate)` | admin | Revokes an edge-gateway session key. |
| `set_paused(paused)` / `is_paused()` | admin / — | Pause or query pause state. |
| `commit_batch(commitment: BatchCommitment)` | admin | Commit a Merkle root + summary stats for a batch. |
| `commit_batch_with_session(delegate, commitment)` | `delegate` | Commit a batch using an active gateway session key. |
| `commit_batch_with_proof(commitment, proof, public_inputs)` | anyone | Permissionlessly commit a batch verified by `ZkVerifier`. |
| `verify_reading(batch_id, timestamp_unix_ms, temp_decidegrees, humidity_decidegrees, device_id, proof_hashes, proof_is_right)` | — | On-chain SHA-256 Merkle proof verification against the committed root. |
| `update_mkt(shipment_id, mkt_decidegrees)` | admin | Store the calculated MKT (tenths of °C) for a shipment. |
| `get_batch(batch_id)` | — | Returns `BatchCommitment`. |
| `get_shipment_batches(shipment_id)` | — | Returns all batch IDs for a shipment. |
| `get_mkt(shipment_id)` | — | Returns MKT in tenths of °C, or `None`. |

**Merkle leaf layout**: `SHA-256(timestamp_ms_8bytes_le || temp_decidegrees_4bytes_le || humidity_decidepercent_4bytes_le || device_id_utf8)`.

---

## BreachOracle

**Purpose**: The authoritative on-chain record of confirmed cold chain violations, supporting both admin-reported breaches (with 24h dispute window) and permissionless ZK-proven breaches.

| Function | Auth | Description |
|----------|------|-------------|
| `init(admin, dispute_window_seconds)` | — | One-time initialisation. Default window: `86400` (24h). |
| `set_shipment_registry(shipment_registry)` | admin | Links `ShipmentRegistry` so breaches automatically call `record_breach`. |
| `set_zk_verifier(verifier)` | admin | Configures the Noir / RISC Zero `ZkVerifierInterface` contract. |
| `set_paused(paused)` / `is_paused()` | admin / — | Pause or query pause state. |
| `report_breach(breach_id, shipment_id, leg_id, breach_type, duration_seconds, max_deviation, evidence_hash)` | admin | Report a breach (enters `Reported` status for dispute window). |
| `report_breach_with_proof(breach_id, shipment_id, leg_id, breach_type, duration_seconds, max_deviation, evidence_hash, proof, public_inputs)` | anyone | Permissionlessly report a ZK-verified breach (immediately `Confirmed`). |
| `dispute_breach(dispute_id, breach_id, filed_by, counter_evidence_hash)` | `filed_by` | File a dispute within the window. |
| `resolve_dispute(dispute_id, confirm_breach)` | admin | Resolve: `true` = `Confirmed`, `false` = `Overturned`. |
| `get_breach(breach_id)` | — | Returns `BreachRecord`. |
| `get_shipment_breaches(shipment_id)` | — | Returns all breach IDs for a shipment. |
| `is_breach_actionable(breach_id)` | — | `true` if `Confirmed` OR past dispute window in `Reported` status. |

**BreachType enum**: `TemperatureExcursion` | `HumidityExcursion` | `ShockEvent` | `CustodyGap` | `SensorTamper` | `MktExceeded`

**BreachStatus**: `Reported` → `Disputed` → `Confirmed` / `Overturned`

---

## InsuranceVault

**Purpose**: Multi-currency, yield-capable, cross-chain-enabled parametric insurance vault.

| Function | Auth | Description |
|----------|------|-------------|
| `init(admin, usdc_token, breach_oracle)` | — | One-time initialisation with default USDC SAC and `BreachOracle`. |
| `set_shipment_registry(shipment_registry)` | admin | Links `ShipmentRegistry` so `expire_policy` becomes permissionless upon `Delivered`. |
| `set_breach_oracle(breach_oracle)` | admin | Updates the trusted `BreachOracle` contract. |
| `set_yield_adapter(adapter)` | admin | Configures a Blend v2.1 / tokenized treasury yield adapter for idle collateral. |
| `set_bridge_adapter(bridge)` | admin | Configures a cross-chain bridge adapter (CCTP / Axelar / LayerZero). |
| `set_paused(paused)` / `is_paused()` | admin / — | Pause or query pause state. |
| `create_policy(policy_id, shipment_id, insurer, beneficiary, premium_stroops, payout_stroops, min_breach_duration_seconds)` | `insurer` | Funds a policy in default USDC. |
| `create_policy_with_asset(params: CreatePolicyParams)` | `insurer` | Funds a policy in any SAC asset (`USDC`, `EURC`, `PYUSD`, `USDT0`, `YLDS`, etc.) with optional cross-chain `destination_chain` & `destination_address`. |
| `pay_premium(policy_id, payer)` | `payer` | Payer transfers `premium_stroops`. Policy moves to `Active`. |
| `trigger_payout(policy_id, breach_id)` | anyone | Verifies actionable qualifying breach; withdraws from yield adapter if configured; pays beneficiary (local SAC or bridge) and returns premium + yield to insurer. |
| `expire_policy(policy_id)` | anyone (if `ShipmentRegistry` linked & `Delivered`) or admin | Returns principal + premium + accrued yield to insurer. |
| `cancel_policy(policy_id)` | `insurer` | Cancels a `Created` policy and refunds collateral + yield. |
| `get_policy(policy_id)` | — | Returns `Policy`. |

**PolicyStatus**: `Created` → `Active` → `PaidOut` / `Expired` / `Cancelled`
