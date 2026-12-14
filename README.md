# FrostLedger

**On-chain cold chain integrity protocol on Stellar Soroban.**

IoT sensors commit tamper-proof temperature logs as Merkle batches across every custody handoff. An AI backend detects excursions in real time. Parametric insurance payouts release automatically — no adjuster, no claim form. Anyone can scan a QR code and verify the unbroken condition of a shipment from factory to bedside.

Built for the [Stellar Wave Program](https://www.drips.network/wave/stellar/repos) on Drips.

---

## The problem

**Fifty percent of vaccines globally are wasted**, partly because cold chain failures go undetected or unrecorded. The existing solutions — Sensitech, Controlant, IBM Food Trust — are centralised, expensive, permissioned, and produce records that live in a single company's database. A manufacturer cannot independently verify what a 3PL recorded. A hospital cannot independently verify what a distributor claims. When a drug reaches the patient at the wrong temperature, there is usually no tamper-proof record of where the failure happened or who was responsible.

**From January 2026**, FDA enforcement under DSCSA and 21 CFR Part 211 requires temperature tracking at every node, records retained for two years, and a complete audit trail delivered to an inspector within 24–48 hours. EU GDP imposes equivalent obligations. The industry does not have a neutral, verifiable, open alternative to centralised temperature logging platforms.

FrostLedger is that alternative.

---

## How it works

```
IoT Sensor  ──→  .NET Backend  ──→  Merkle Batch  ──→  Soroban On-Chain
(Ed25519 sig)   (anomaly detect)   (SHA-256 root)      (ConditionPassport)
                     │
              breach detected?
                     │
                     ▼
              BreachOracle  ──→  InsuranceVault  ──→  USDC payout
              (on-chain)         (parametric)          (automatic)
                                                            │
                                                     Recipient scans QR
                                                     → sees full history
                                                     → verifies any reading
```

**Every 5 minutes**, the backend batches all sensor readings into a Merkle tree and commits the root to the `ConditionPassport` Soroban contract. Raw readings are stored in PostgreSQL. The Merkle root is the cryptographic proof that those readings existed and have not been altered — anyone can verify any individual reading by computing its proof path against the committed root.

**Every custody handoff** between parties (manufacturer → 3PL → distributor → pharmacy) is recorded in the `CustodyLedger` contract. The outgoing party commits the Merkle root of all readings they collected; the incoming party accepts with knowledge of that root. Neither party can retroactively change the custody record.

**When a breach is detected**, the AI backend writes a `BreachRecord` to the `BreachOracle` contract. There is a 24-hour dispute window during which the custodian may challenge the breach with counter-evidence. After the window (or after explicit confirmation), the breach is actionable — meaning anyone may call `InsuranceVault.trigger_payout()` and the USDC payout transfers automatically to the beneficiary.

---

## Five Soroban contracts

| Contract | Responsibility |
|----------|---------------|
| `ShipmentRegistry` | Authoritative registry of all shipments. Status lifecycle: Registered → InTransit → Delivered / Breached / Recalled |
| `CustodyLedger` | Two-party handoff protocol. Each handoff commits a Merkle root and requires both parties to sign |
| `ConditionPassport` | Cryptographic commitment store. Merkle roots, batch summaries, MKT per shipment |
| `BreachOracle` | Confirmed violations. 24-hour dispute window. Admin-resolvable. Queryable by InsuranceVault |
| `InsuranceVault` | Parametric USDC insurance. Payout on qualifying breach — no adjuster, callable by anyone |

---

## Stack

| Layer | Technology |
|-------|-----------|
| Smart contracts | Rust / Soroban |
| IoT ingestion + AI anomaly detection | .NET 9 (ML.NET, ONNX) |
| Merkle batching | Custom .NET implementation (SHA-256) |
| MKT calculation | Arrhenius equation per USP §1079 |
| Stellar interaction | stellar-dotnet-sdk |
| REST API | ASP.NET Core 9, Swagger/OpenAPI |
| Frontend | Angular 20 (standalone components, signals) |
| Wallet integration | Freighter |
| Database (off-chain readings) | PostgreSQL |
| IoT protocol | MQTT (MQTTnet) + HTTP fallback |

---

## AI anomaly detection

The `.NET AnomalyDetector` runs four checks on every reading:

1. **Excursion tracking** — detects when temperature exits the allowed range, tracks duration and peak deviation, writes a `BreachEvent` when excursion ends.
2. **Predictive warning** — linear regression over the last 10 readings projects temperature 5 minutes ahead. Alerts logistics staff before a breach occurs.
3. **Sensor flatline** — if 5 consecutive readings are identical to 3 decimal places, the device is flagged for SensorTamper (genuine sensors always have micro-noise).
4. **Custody gap** — if the gap between consecutive readings exceeds the shipment's configured threshold (default 10 minutes), a `CustodyGap` breach is raised.

The detector also calculates **Mean Kinetic Temperature (MKT)** — the regulatory-standard single equivalent temperature for a variable history (Arrhenius equation, default ΔH = 83.14 kJ/mol per USP §1079). MKT is committed to `ConditionPassport` and included in the audit report.

---

## Regulatory compliance

FrostLedger is designed to satisfy:

- **FDA DSCSA / 21 CFR Part 211**: temperature tracked at every node, 2-year retention, 24–48h audit trail delivery.
- **EU GDP (Good Distribution Practice)**: continuous monitoring, deviation handling, MKT calculation, traceable audit records.

See [`docs/guides/regulatory-compliance.md`](docs/guides/regulatory-compliance.md) for the full compliance mapping.

---

## Repository structure

```
frostledger/
├── contracts/                          # Soroban Rust contracts
│   ├── shipment-registry/              #   ShipmentRegistry
│   ├── custody-ledger/                 #   CustodyLedger
│   ├── condition-passport/             #   ConditionPassport
│   ├── breach-oracle/                  #   BreachOracle
│   └── insurance-vault/               #   InsuranceVault
├── backend/                            # .NET 9 solution
│   ├── FrostLedger.Api/               #   ASP.NET Core REST API
│   ├── FrostLedger.Ingestor/          #   IoT ingest + Merkle batch commit
│   ├── FrostLedger.AnomalyDetector/   #   ML excursion + flatline + gap
│   ├── FrostLedger.AuditService/      #   Audit report generation (PDF/JSON)
│   ├── FrostLedger.Common/            #   Shared models, MerkleTree, MKT
│   └── FrostLedger.Tests/             #   xUnit tests
├── frontend/                           # Angular 20 SPA
│   └── src/app/
│       ├── core/services/             #   ApiService, WalletService (signals)
│       └── features/
│           ├── manufacturer/          #   Shipment creation + dashboard
│           ├── logistics/             #   Custody handoff + reading upload
│           ├── recipient/             #   QR passport viewer
│           └── regulator/             #   Audit export + search
├── docs/
│   ├── architecture/overview.md       #   System diagram + data flows
│   ├── contracts/contract-reference.md#   Full function reference
│   └── guides/
│       ├── development-setup.md       #   Local dev environment
│       └── regulatory-compliance.md  #   FDA/EU GDP compliance mapping
└── scripts/
    ├── deploy_contracts.sh            #   Deploy all five contracts to testnet
    └── simulate_shipment.sh           #   End-to-end demo
```

---

## Quick start

### Prerequisites

- Rust + wasm32 target (`rustup target add wasm32-unknown-unknown`)
- stellar CLI (`cargo install --locked stellar-cli --features opt`)
- .NET 9 SDK
- Node.js ≥ 22, Angular CLI 20
- Docker (for local PostgreSQL)
- Freighter browser extension

### Run locally

```bash
# 1. Start PostgreSQL
docker run --name frostledger-pg \
  -e POSTGRES_USER=frostledger -e POSTGRES_PASSWORD=changeme \
  -e POSTGRES_DB=frostledger -p 5432:5432 -d postgres:16

# 2. Build and test Soroban contracts
cargo test

# 3. Deploy contracts to testnet
export DEPLOYER_SECRET=SXXX...
./scripts/deploy_contracts.sh

# 4. Run the .NET API
cd backend && dotnet run --project FrostLedger.Api

# 5. Run the Angular frontend
cd frontend && npm install && ng serve

# 6. Run the end-to-end demo
./scripts/simulate_shipment.sh
```

The condition passport is at `http://localhost:4200/passport/<SHIPMENT_ID>`.

For detailed setup instructions see [`docs/guides/development-setup.md`](docs/guides/development-setup.md).

---

## Why this is different from existing solutions

| Feature | Centralised (Sensitech, etc.) | FrostLedger |
|---------|------------------------------|-------------|
| Record mutability | Mutable inside vendor DB | Immutable Merkle roots on Stellar |
| Independent verification | Not possible | Anyone can verify any reading with Merkle proof |
| Multi-party custody | Each party maintains own records | Single shared ledger, two-party signed handoffs |
| Insurance payout | Manual claim, adjuster required | Automatic on confirmed breach, no human needed |
| Vendor lock-in | Proprietary platform | Open source, open protocol |
| Cost | $420K+ first-year (industry estimate) | Fraction of a cent per batch commit |
| Regulatory audit | Manual PDF export | On-chain proof + generated report in seconds |

---

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Issues labelled `good first issue` are
a good starting point. Wave contributions welcome — this repo participates in
the [Stellar Wave Program](https://www.drips.network/wave/stellar/repos).

## Security

See [SECURITY.md](SECURITY.md) for the responsible disclosure policy.

## License

Apache 2.0 — see [LICENSE](LICENSE).
