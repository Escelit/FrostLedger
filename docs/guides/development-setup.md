# Development Setup

## Prerequisites

| Tool | Version | Install |
|------|---------|---------|
| Rust | ≥ 1.81 | `curl --proto '=https' --tlsv1.2 -sSf https://sh.rustup.rs \| sh` |
| wasm32 target | — | `rustup target add wasm32-unknown-unknown` |
| stellar CLI | ≥ 0.9 | `cargo install --locked stellar-cli --features opt` |
| .NET SDK | 9.0 | https://dotnet.microsoft.com/download |
| Node.js | ≥ 22 | `nvm install 22` |
| Angular CLI | 20.x | `npm install -g @angular/cli@20` |
| Docker + Compose | — | For local PostgreSQL |
| Freighter wallet | latest | Chrome/Firefox extension |

---

## 1. Clone and configure

```bash
git clone https://github.com/your-org/frostledger.git
cd frostledger
cp backend/FrostLedger.Api/appsettings.json backend/FrostLedger.Api/appsettings.Development.json
# Edit appsettings.Development.json with your local settings
```

---

## 2. Start local infrastructure

```bash
# PostgreSQL
docker run --name frostledger-pg -e POSTGRES_USER=frostledger \
  -e POSTGRES_PASSWORD=changeme -e POSTGRES_DB=frostledger \
  -p 5432:5432 -d postgres:16

# (Optional) Local MQTT broker for IoT testing
docker run --name frostledger-mqtt -p 1883:1883 -d eclipse-mosquitto
```

---

## 3. Build and test Soroban contracts

```bash
# Build all contracts
cargo build --release --target wasm32-unknown-unknown

# Run all contract unit tests
cargo test

# Run tests for a specific contract
cargo test -p shipment-registry
cargo test -p breach-oracle
```

---

## 4. Deploy contracts to testnet

```bash
# Fund a testnet account
stellar account fund GXXX...  # or use Stellar Laboratory

export DEPLOYER_SECRET=SXXX...
./scripts/deploy_contracts.sh
# Addresses written to .env.contracts
```

---

## 5. Run the .NET backend

```bash
cd backend

# Restore packages
dotnet restore

# Apply database migrations (EF Core)
dotnet ef database update --project FrostLedger.Ingestor

# Run the API
dotnet run --project FrostLedger.Api

# API available at http://localhost:5000
# Swagger UI at http://localhost:5000 (dev mode)

# Run tests
dotnet test
```

---

## 6. Run the Angular frontend

```bash
cd frontend
npm install
ng serve
# Frontend available at http://localhost:4200
```

---

## 7. Run the end-to-end demo

With the API running (step 5) and contracts deployed (step 4):

```bash
./scripts/simulate_shipment.sh
# Then open http://localhost:4200/passport/<SHIPMENT_ID>
```

---

## Environment variables

| Variable | Required | Description |
|----------|----------|-------------|
| `DEPLOYER_SECRET` | Scripts only | Stellar secret key for contract deployment |
| `ConnectionStrings__Postgres` | Backend | PostgreSQL connection string |
| `Stellar__Contracts__ShipmentRegistry` | Backend | Deployed contract address |
| `Stellar__Contracts__CustodyLedger` | Backend | Deployed contract address |
| `Stellar__Contracts__ConditionPassport` | Backend | Deployed contract address |
| `Stellar__Contracts__BreachOracle` | Backend | Deployed contract address |
| `Stellar__Contracts__InsuranceVault` | Backend | Deployed contract address |

All contract addresses are auto-populated from `.env.contracts` when you
source it in your shell, or set them in `appsettings.Development.json`.

---

## Project structure

```
frostledger/
├── contracts/                  # Soroban Rust contracts
│   ├── shipment-registry/
│   ├── custody-ledger/
│   ├── condition-passport/
│   ├── breach-oracle/
│   └── insurance-vault/
├── backend/                    # .NET 9 solution
│   ├── FrostLedger.Api/        # ASP.NET Core Web API
│   ├── FrostLedger.Ingestor/   # IoT ingestion + batch commit worker
│   ├── FrostLedger.AnomalyDetector/  # ML-based excursion detection
│   ├── FrostLedger.AuditService/     # Audit report generation
│   ├── FrostLedger.Common/     # Shared models, Merkle, MKT
│   └── FrostLedger.Tests/      # xUnit test suite
├── frontend/                   # Angular 20 app
│   └── src/app/
│       ├── core/services/      # ApiService, WalletService
│       └── features/
│           ├── manufacturer/   # Shipment creation dashboard
│           ├── logistics/      # Custody handoff UI
│           ├── recipient/      # QR passport viewer
│           └── regulator/      # Audit export search
├── docs/
│   ├── architecture/           # System diagrams
│   ├── contracts/              # Contract reference
│   ├── api/                    # REST API reference
│   └── guides/                 # Setup, contributing
└── scripts/                    # Deployment and demo scripts
```
