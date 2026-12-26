# FrostLedger

**On-chain cold chain integrity protocol on Stellar Soroban.**

IoT sensors commit tamper-proof temperature logs as Merkle batches across every custody handoff. An AI backend detects excursions in real time. Parametric insurance payouts release automatically — no adjuster, no claim form. Anyone can scan a QR code and verify the unbroken condition of a shipment from factory to bedside.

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

All five contracts are deployed and wired on **Stellar Testnet** (see [`contracts/stellar-registry.json`](contracts/stellar-registry.json)):

| Contract | Responsibility | Live Testnet Contract ID |
|----------|---------------|--------------------------|
| `ShipmentRegistry` | Authoritative shipment registry (`Registered` → `InTransit` → `Delivered` / `Breached` / `Recalled`) | `CAKJBN5XOZZCIJ6YVEWFFRIQ3Y3SCMEL5YYVAXIQJF3X7MKXPSADMPLO` |
| `CustodyLedger` | Two-party handoff protocol with Merkle root commits & delegated 3PL scanner keys | `CAVNSWPESRXYKYWI4JKG63LXOP2CMIM2N2KVVBUCOBPXVK4Y6LY6H4U4` |
| `ConditionPassport` | Merkle roots, on-chain `verify_reading`, MKT, gateway session keys & ZK-proven commits | `CDK4BCD4YUXL45RCCYWLHMCJNJMHNWOFGHXDQFBY7X32ANYV5XEBSQFP` |
| `BreachOracle` | Confirmed violations, 24h dispute window, and permissionless ZK-proven breach reporting | `CCX5HHCUHFJIN7P637XME426OQVON7TA7BS27Y7WPDKBTCUBXWWSQ33N` |
| `InsuranceVault` | Multi-currency parametric insurance (`USDC`/`EURC`/`PYUSD`/`YLDS`), yield & bridge adapters | `CAUAHMJCF7G7CJ2Y2KG4AAR56ASI7NGNLRIFBR3PSGZ5ZYFYT6LAISEM` |

---

## Stack

| Layer | Technology |
|-------|-----------|
| Smart contracts | Rust / Soroban SDK 22.0.0 (`wasm32v1-none`) |
| IoT ingestion + AI anomaly detection | .NET 9 (Ed25519 signature verification, excursion/flatline/gap/predictive detector) |
| Merkle batching | Custom .NET SHA-256 binary tree + on-chain `ConditionPassport.verify_reading` |
| MKT calculation | Arrhenius equation per USP §1079 |
| Stellar interaction | Soroban JSON-RPC + Stellar CLI (`SorobanStellarClient`) |
| REST API & Agent Payments | ASP.NET Core 9, Swagger/OpenAPI, **x402 / MPP** HTTP 402 micropayment middleware |
| Persistence | EF Core PostgreSQL (`FrostLedgerDbContext`) + `InMemoryFrostLedgerStore` dev mode |
| Frontend | Angular 20 (standalone components, signals, `@stellar/stellar-sdk` client-side XDR signing) |
| Wallet integration | Varial (formerly Freighter), legacy Freighter, MetaMask Stellar support |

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
│   ├── stellar-registry.json           #   Contract manifest & Testnet IDs
│   ├── shipment-registry/              #   ShipmentRegistry
│   ├── custody-ledger/                 #   CustodyLedger
│   ├── condition-passport/             #   ConditionPassport
│   ├── breach-oracle/                  #   BreachOracle
│   └── insurance-vault/                #   InsuranceVault
├── backend/                            # .NET 9 solution
│   ├── FrostLedger.Api/                #   ASP.NET Core REST API + x402 middleware
│   ├── FrostLedger.Ingestor/           #   IoT ingest, Soroban client & EF Core Postgres DbContext
│   ├── FrostLedger.AnomalyDetector/    #   Excursion + flatline + gap + predictive detector
│   ├── FrostLedger.AuditService/       #   Audit report generation (JSON/PDF)
│   ├── FrostLedger.Common/             #   Shared models, MerkleTree, MKT, Ed25519 verifier
│   └── FrostLedger.Tests/              #   xUnit tests
├── frontend/                           # Angular 20 SPA
│   └── src/app/
│       ├── core/services/              #   ApiService, WalletService, SorobanTxService
│       └── features/
│           ├── manufacturer/           #   Shipment creation + QR label
│           ├── logistics/              #   Custody handoff + Soroban signing
│           ├── insurer/                #   Parametric policy underwriting (USDC/EURC/YLDS)
│           ├── recipient/              #   QR passport viewer
│           └── regulator/              #   Audit export + search
├── docs/
│   ├── architecture/overview.md        #   System diagram + data flows
│   ├── contracts/contract-reference.md #   Full function reference
│   └── guides/
│       ├── development-setup.md        #   Local dev environment
│       └── regulatory-compliance.md    #   FDA/EU GDP compliance mapping
└── scripts/
    ├── deploy_contracts.sh             #   Deploy & wire all five contracts
    └── simulate_shipment.sh            #   End-to-end signed telemetry demo
```

---

## Quick start

### Prerequisites

- Rust + `wasm32v1-none` target (`rustup target add wasm32v1-none`)
- Stellar CLI (`cargo install --locked stellar-cli --features opt`)
- .NET 9 SDK (or .NET 10 SDK with `DOTNET_ROLL_FORWARD=Major`)
- Node.js ≥ 22, Angular CLI 20
- Docker (optional, for local PostgreSQL when `Persistence:Provider` is `Postgres`)
- Varial (formerly Freighter) or MetaMask Stellar wallet extension

### Run locally

```bash
# 1. Build and test Soroban contracts
cargo test

# 2. Deploy & wire contracts to testnet (or reuse .env.contracts)
stellar keys generate frostledger-testnet --network testnet --fund
export DEPLOYER_IDENTITY=frostledger-testnet
./scripts/deploy_contracts.sh testnet

# 3. Run the .NET API
dotnet run --project backend/FrostLedger.Api --urls http://localhost:5000

# 4. Run the Angular frontend
cd frontend && npm install --legacy-peer-deps && npm start

# 5. Run the end-to-end signed telemetry demo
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
a good starting point.

## Security

See [SECURITY.md](SECURITY.md) for the responsible disclosure policy.

## License

Apache 2.0 — see [LICENSE](LICENSE).
