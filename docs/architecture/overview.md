# Architecture Overview

## System diagram

```
┌─────────────────────────────────────────────────────────────────────┐
│                        Physical World                               │
│                                                                     │
│   IoT Sensor (Ed25519 key)  ──→  Edge Gateway  ──→  MQTT / HTTP    │
└──────────────────────────────────────────┬──────────────────────────┘
                                           │
                                           ▼
┌─────────────────────────────────────────────────────────────────────┐
│                     .NET Backend (FrostLedger API)                  │
│                                                                     │
│  X402PaymentMiddleware (HTTP 402 agent micropayments)               │
│  IngestController  ──→  BatchCommitService  ──→  MerkleTree        │
│         │                      │                                    │
│         │             AnomalyDetector                               │
│         │           (TemperatureExcursionDetector,                  │
│         │            flatline, gap, predictive)                     │
│         │                      │                                    │
│         │             AuditService (AuditReport)                    │
│         │                      │                                    │
│         │             IFrostLedgerStore                             │
│         │           (PostgresFrostLedgerStore / InMemory)           │
│         └──────────┬───────────┘                                    │
│                    │                                                │
│            SorobanStellarClient (Soroban RPC + Stellar CLI)         │
└────────────────────┬────────────────────────────────────────────────┘
                     │  Soroban RPC / Horizon
                     ▼
┌─────────────────────────────────────────────────────────────────────┐
│                    Stellar Blockchain (Soroban)                     │
│                                                                     │
│  ┌─────────────────┐  ┌─────────────────┐  ┌──────────────────┐   │
│  │ ShipmentRegistry│  │  CustodyLedger  │  │ConditionPassport │   │
│  │                 │  │                 │  │                  │   │
│  │ create_shipment │  │initiate_handoff │  │  commit_batch    │   │
│  │ record_breach   │  │ accept_handoff  │  │  update_mkt      │   │
│  │ deliver/recall  │  │ expire_handoff  │  │  verify_reading  │   │
│  └────────┬────────┘  └────────┬────────┘  └────────┬─────────┘   │
│           │                   │                     │             │
│           └─────────┬─────────┘                     │             │
│                     │                               │             │
│            ┌────────▼────────┐           ┌──────────▼──────────┐  │
│            │  BreachOracle   │           │   InsuranceVault    │  │
│            │                 │◄──────────│                     │  │
│            │ report_breach   │           │  create_policy      │  │
│            │ dispute_breach  │           │  pay_premium        │  │
│            │ resolve_dispute │           │  trigger_payout     │  │
│            └─────────────────┘           └─────────────────────┘  │
└─────────────────────────────────────────────────────────────────────┘
                     │
                     ▼
┌─────────────────────────────────────────────────────────────────────┐
│                   Angular 20 Frontend                               │
│                                                                     │
│  WalletService (Varial / Freighter / MetaMask) + SorobanTxService   │
│                                                                     │
│  /manufacturer   → CreateShipmentComponent                          │
│  /logistics      → LogisticsHandoffComponent (Soroban XDR signing)  │
│  /insurer        → InsurerVaultComponent (multi-asset policies)     │
│  /passport/:id   → PassportViewerComponent (QR landing page)        │
│  /regulator      → RegulatorAuditComponent (JSON/PDF export)        │
└─────────────────────────────────────────────────────────────────────┘
```

## Data flow: ingest → commit → verify

```
1. Sensor sends reading (signed with Ed25519 device key)
         │
2. IngestController validates signature, calls BatchCommitService.Enqueue()
         │
3. AnomalyDetector.Analyse() checks for excursions in real time
         │
4. Every 300s: BatchFlushWorker triggers BatchCommitService.FlushAll()
         │
5. MerkleTree built from buffered readings
         │
6. StellarClient.CommitBatch() → ConditionPassport.commit_batch(merkle_root, ...)
         │
7. Full readings persisted to PostgreSQL (for audit exports)
         │
8. If breach detected → BreachOracle.report_breach()
         │            → ShipmentRegistry.record_breach()
         │
9. After dispute window → InsuranceVault.trigger_payout() [callable by anyone]
         │
10. Recipient scans QR → Angular loads /passport/:shipmentId
         │
11. Frontend calls GET /api/v1/shipments/:id/passport
         │
12. User calls POST /api/v1/shipments/:id/verify-reading with proof
         │
13. Backend rebuilds Merkle path, verifies against committed root
```

## Why Stellar

- **Low fees**: committing a 32-byte Merkle root costs fractions of a cent,
  making it economical to commit batches every 5 minutes across thousands of shipments.
- **5-second finality**: breach events appear on-chain almost immediately,
  enabling real-time regulatory alerting.
- **USDC native**: the InsuranceVault uses USDC directly via SAC — no bridge,
  no wrapped token.
- **Soroban**: strongly-typed Rust contracts with deterministic execution and
  built-in storage TTL management.
- **X-Ray (Protocol 25)**: ZK proof support opens a future upgrade path where
  temperature readings can be proved without revealing competitor shipping routes.

## Storage strategy

| Data | Where stored | Why |
|------|-------------|-----|
| Shipment metadata, status | Soroban persistent storage | Needs on-chain authority |
| Handoff signatures | Soroban persistent storage | Multi-party accountability |
| Merkle roots (batch commitments) | Soroban persistent storage | Tamper-evident anchoring |
| MKT values | Soroban persistent storage | Regulatory compliance |
| Breach records | Soroban persistent storage | Insurance trigger authority |
| Raw sensor readings (all) | PostgreSQL | Volume — 5-min batch × many devices |
| Audit report PDFs | Generated on demand | Not stored permanently |

## Security model

- **Device authentication**: Ed25519 signatures on every reading. Devices have
  hardware-generated keys; the backend holds only public keys.
- **Admin key**: the Soroban admin key (used to call `commit_batch`,
  `report_breach`, etc.) should be a multi-sig in production.
- **Dispute window**: 24 hours during which any custodian can challenge a breach.
  Prevents the backend oracle from unilaterally triggering payouts.
- **Insurance vault**: anyone can call `trigger_payout` once a breach is
  actionable — the vault cannot be blocked by the insurer.
