# Security Policy

## Supported versions

| Version | Supported |
|---------|-----------|
| `main` (testnet) | ✅ Active development |
| Tagged releases | ✅ Patch fixes backported |

## Reporting a vulnerability

**Do not open a public GitHub issue for security vulnerabilities.**

Email: security@frostledger.dev  
PGP key: available on request.

We will acknowledge receipt within 48 hours and aim to publish a fix within 14 days for critical issues.

## Scope

The following are in scope:

- All five Soroban smart contracts
- The .NET backend services (Ingestor, AnomalyDetector, AuditService, Api)
- The Angular frontend
- The Stellar transaction signing flows

Out of scope: third-party dependencies (report to their maintainers directly), the Stellar protocol itself.

## Disclosure policy

We follow responsible disclosure. Once a fix is released, we will publish a security advisory crediting the reporter (unless they prefer to remain anonymous).
