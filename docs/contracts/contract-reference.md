# Contract Reference

All five contracts are in `contracts/`. Each is an independent Soroban
(Rust) smart contract that can be deployed and upgraded separately.

---

## ShipmentRegistry

**Purpose**: The authoritative registry of all shipments. Every other
contract references shipments by `shipment_id`.

| Function | Auth | Description |
|----------|------|-------------|
| `init(admin)` | — | One-time initialisation. Sets admin address. |
| `create_shipment(shipment_id, manufacturer, product_hash, temp_min_decidegrees, temp_max_decidegrees, humidity_max_decidegrees)` | `manufacturer` | Register a new shipment. `shipment_id` must be unique. Temperature in tenths of °C. |
| `update_custodian(shipment_id, new_custodian, new_status)` | admin | Called by CustodyLedger after a handoff. |
| `record_breach(shipment_id)` | admin | Called by BreachOracle. Increments breach counter, sets status to `Breached`. |
| `deliver(shipment_id)` | current custodian | Mark shipment delivered. |
| `recall(shipment_id)` | manufacturer | Recall shipment regardless of condition. |
| `get_shipment(shipment_id)` | — | Returns full `ShipmentState`. |
| `shipment_count()` | — | Total shipments ever registered. |

**ShipmentStatus enum**: `Registered` → `InTransit` → `Delivered` / `Breached` / `Recalled`

---

## CustodyLedger

**Purpose**: Records custody handoffs between parties. Implements a
two-step accept protocol to prevent unilateral custody manipulation.

| Function | Auth | Description |
|----------|------|-------------|
| `init(admin)` | — | One-time initialisation. |
| `initiate_handoff(handoff_id, shipment_id, from, to, condition_root)` | `from` | Start a handoff. `condition_root` = Merkle root of readings during this leg. |
| `accept_handoff(handoff_id)` | `to` | Accept custody. Custody transfers on-chain. |
| `reject_handoff(handoff_id)` | `to` | Reject. Custody stays with `from`. |
| `expire_handoff(handoff_id)` | admin | Mark a never-accepted handoff as expired (custody gap). |
| `get_handoff(handoff_id)` | — | Returns `Handoff` struct. |
| `get_shipment_handoffs(shipment_id)` | — | Returns all handoff IDs for a shipment in order. |

**HandoffStatus**: `Pending` → `Accepted` / `Rejected` / `Expired`

**Two-party commit rule**: the outgoing party commits the condition root
(the Merkle root of all readings they collected) when initiating. The
incoming party accepts with knowledge of that root. Neither party can
retroactively change the committed readings.

---

## ConditionPassport

**Purpose**: The cryptographic commitment layer. Stores Merkle roots of
sensor reading batches — not raw readings (cost-prohibitive on-chain).

| Function | Auth | Description |
|----------|------|-------------|
| `init(admin)` | — | One-time initialisation. |
| `commit_batch(batch_id, shipment_id, leg_id, merkle_root, reading_count, min_temp, max_temp, min_humidity, max_humidity, period_start, period_end, anomaly_flagged)` | admin | Commit a Merkle root for a 5-minute batch. |
| `update_mkt(shipment_id, mkt_decidegrees)` | admin | Store the calculated MKT for a shipment. |
| `get_batch(batch_id)` | — | Returns `BatchCommitment`. |
| `get_shipment_batches(shipment_id)` | — | Returns all batch IDs for a shipment. |
| `get_mkt(shipment_id)` | — | Returns MKT in tenths of °C, or None. |

**Merkle root format**: SHA-256 binary (32 bytes), stored as `BytesN<32>`.
Leaf = `SHA-256(timestamp_ms_8bytes || temp_decidegrees_4bytes || humidity_decidepercent_4bytes || device_id_utf8)`.

**Proof verification**: Call the .NET backend `POST /api/v1/shipments/:id/verify-reading`
with the reading and its Merkle proof path. The backend recomputes the root
and checks it against the committed value.

---

## BreachOracle

**Purpose**: The authoritative on-chain record of confirmed cold chain violations.
The InsuranceVault queries this contract to determine payout eligibility.

| Function | Auth | Description |
|----------|------|-------------|
| `init(admin, dispute_window_seconds)` | — | One-time initialisation. Default window: 86400 (24h). |
| `report_breach(breach_id, shipment_id, leg_id, breach_type, duration_seconds, max_deviation, evidence_hash)` | admin | Report a confirmed breach. |
| `dispute_breach(dispute_id, breach_id, filed_by, counter_evidence_hash)` | `filed_by` | File a dispute within the window. |
| `resolve_dispute(dispute_id, confirm_breach)` | admin | Resolve: `true` = breach stands, `false` = overturned. |
| `get_breach(breach_id)` | — | Returns `BreachRecord`. |
| `get_shipment_breaches(shipment_id)` | — | Returns all breach IDs for a shipment. |
| `is_breach_actionable(breach_id)` | — | True if confirmed OR past dispute window. |

**BreachType enum**: `TemperatureExcursion` | `HumidityExcursion` | `ShockEvent` | `CustodyGap` | `SensorTamper` | `MktExceeded`

**BreachStatus**: `Reported` → `Disputed` → `Confirmed` / `Overturned`

---

## InsuranceVault

**Purpose**: Parametric insurance. No claim form. No adjuster. Payout
releases automatically when a qualifying breach is actionable.

| Function | Auth | Description |
|----------|------|-------------|
| `init(admin, usdc_token)` | — | One-time initialisation. `usdc_token` = USDC SAC address. |
| `create_policy(policy_id, shipment_id, insurer, beneficiary, premium_stroops, payout_stroops, min_breach_duration_seconds)` | `insurer` | Insurer funds vault with `payout_stroops` USDC. |
| `pay_premium(policy_id, payer)` | `payer` | Payer transfers `premium_stroops` USDC. Policy goes `Active`. |
| `trigger_payout(policy_id, breach_id, breach_oracle)` | anyone | Verifies breach actionable and qualifying; pays out to beneficiary. |
| `expire_policy(policy_id)` | admin | Returns all funds to insurer after confirmed delivery. |
| `get_policy(policy_id)` | — | Returns `Policy`. |

**PolicyStatus**: `Created` → `Active` → `PaidOut` / `Expired` / `Cancelled`

**Payout condition** (all must be true):
1. Policy is `Active`.
2. `breach_oracle.is_breach_actionable(breach_id)` returns `true`.
3. `breach.shipment_id == policy.shipment_id`.
4. `breach.duration_seconds >= policy.min_breach_duration_seconds`.

**Token amounts**: all amounts are in USDC stroops (1 USDC = 10,000,000 stroops).
