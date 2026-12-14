# Regulatory Compliance Guide

FrostLedger is designed to satisfy the temperature monitoring and audit trail
requirements of the two most demanding pharmaceutical cold chain regulations:
**FDA DSCSA / 21 CFR Part 211** (United States) and **EU GDP** (European Union).

---

## FDA DSCSA / 21 CFR Part 211

**Requirement**: From January 2026, temperature must be tracked at every
storage, transfer, and cross-dock node. Records must be retained for at
least two years and a complete audit trail must be deliverable to an FDA
inspector within 24–48 hours of request.

| FDA Requirement | FrostLedger Implementation |
|----------------|---------------------------|
| Temperature tracked at every node | CustodyLedger records every handoff; ConditionPassport commits Merkle root per 5-minute batch per leg |
| Records retained ≥ 2 years | Raw readings in PostgreSQL (operator-configured retention); Merkle roots in Soroban persistent storage (indefinite) |
| Audit trail within 24–48h | `GET /api/v1/shipments/:id/audit-report?format=pdf` generates a signed PDF in seconds |
| Tamper-evident records | Merkle roots on immutable blockchain; any reading verifiable against committed root |
| Chain of custody | CustodyLedger records `from`, `to`, timestamps, and condition root for every handoff |

---

## EU GDP (Good Distribution Practice)

**Requirement**: EU GDP requires pharmaceutical distributors to demonstrate
continuous temperature monitoring with:
- Representative mapping of storage locations
- Permanent monitoring at risk-based locations
- Traceable calibration records
- Tested alarms and documented incident handling
- Periodic review

| EU GDP Requirement | FrostLedger Implementation |
|-------------------|---------------------------|
| Continuous monitoring | 5-minute batch windows; gap detection flags gaps > 10 minutes as `CustodyGap` breach |
| Temperature mapping | Multiple device IDs per shipment; per-device readings stored in PostgreSQL |
| Deviation handling | AnomalyDetector writes `BreachOracle` record; email/webhook alerts via backend |
| MKT calculation | `MeanKineticTemperature.Calculate()` using Arrhenius equation per USP §1079; committed on-chain |
| Audit-ready records | Full condition passport with per-batch Merkle proofs; each reading independently verifiable |

---

## Mean Kinetic Temperature (MKT)

MKT is defined in USP §1079 and ICH Q1A as the single constant temperature
that would produce the same thermal degradation as the actual variable
temperature history.

**Formula used** (Arrhenius):

```
MKT = (ΔH/R) / -ln( Σ(exp(-ΔH/R·Tᵢ)·Δtᵢ) / Σ(Δtᵢ) )
```

Where:
- ΔH = activation energy (default 83,140 J/mol per USP guidelines)
- R = 8.314 J/(mol·K)
- Tᵢ = temperature in Kelvin for interval i
- Δtᵢ = duration of interval i

**Implementation**: `FrostLedger.Common.Mkt.MeanKineticTemperature.Calculate()`

The MKT is committed to the `ConditionPassport` contract via `update_mkt()`
after shipment delivery or on demand. Regulators can read the on-chain MKT
value and verify it against the committed batch data.

---

## Audit report delivery

The `GET /api/v1/shipments/:id/audit-report?format=pdf` endpoint generates a
PDF report containing:

1. Shipment identification (ID, product hash, manufacturer)
2. Allowed temperature and humidity range
3. Journey statistics (overall min/max temp, MKT, total readings)
4. Full custody chain (each party, handoff timestamp, condition root)
5. All Merkle batch commitments (batch ID, root, period, anomaly flag)
6. All breach records (type, duration, peak deviation, evidence hash, status)
7. QR code linking to the live on-chain condition passport
8. Operator signature (Ed25519 over report SHA-256)

The report is generated in seconds and can be emailed directly to an
FDA/EMA inspector. The on-chain data provides independent verification
that the report has not been fabricated post-hoc.

---

## Data sovereignty and GDPR

Raw sensor readings **do not contain personal data** (they contain device IDs,
temperatures, and timestamps). Only the backend operator's configuration
database might contain shipper/recipient names and addresses — this is a
standard business database subject to normal GDPR obligations.

The on-chain data (Merkle roots, breach records, custody signatures) contains
only cryptographic hashes and Stellar addresses. No personal data is stored
on-chain.
