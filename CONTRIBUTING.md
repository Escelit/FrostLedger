# Contributing to FrostLedger

Thank you for considering a contribution. FrostLedger is part of the Stellar Wave Program on Drips.

## Getting started

1. Fork the repository and create a branch from `main`.
2. Read [docs/guides/development-setup.md](docs/guides/development-setup.md) to get your environment running.
3. Make your changes with clear, focused commits (see commit conventions below).
4. Open a pull request against `main` with a description of what you changed and why.

## Commit conventions

We use the [Conventional Commits](https://www.conventionalcommits.org/) format:

```
<type>(scope): <short summary>

<optional body>

<optional footer>
```

Types: `feat`, `fix`, `docs`, `test`, `refactor`, `chore`, `ci`.

Scopes: `contracts`, `backend`, `frontend`, `docs`, `scripts`, `ci`.

Examples:
```
feat(contracts): add breach dispute window to BreachOracle
fix(backend): correct MKT calculation for multi-leg shipments
docs(readme): add architecture diagram description
```

## Code style

- **Rust**: run `cargo fmt` and `cargo clippy` before committing. Zero warnings policy.
- **.NET**: follow the `.editorconfig` at the repo root. Run `dotnet format` before committing.
- **Angular**: run `ng lint` before committing. Standalone components only (Angular 20).

## Testing requirements

- Soroban contracts: all public entry points must have unit tests in `#[cfg(test)]` modules.
- .NET: new services must have matching unit tests in `FrostLedger.Tests`.
- Angular: new components that contain logic must have a `.spec.ts` file.

## Security

If you find a security vulnerability, do **not** open a public issue. Email the maintainers directly. See [SECURITY.md](SECURITY.md).

## Code of Conduct

This project follows the [Contributor Covenant](https://www.contributor-covenant.org/). Be respectful, inclusive, and constructive.
