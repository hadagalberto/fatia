# Security policy

## Supported versions

Fatia has no published releases. Security fixes land on the `main` branch, and only the latest commit there is supported.

## Reporting a vulnerability

Please do not put vulnerability details in a public issue, pull request, or discussion.

Open an issue titled "Security contact request" that contains no technical details, and the maintainer will arrange a private channel. Once the details are shared, describe the affected package (`Fatia`, `Fatia.Vectors`, `Fatia.Extensions.AI`, or the `fatia` CLI), the commit you tested, your operating system and .NET version, and a minimal reproduction. Use synthetic data only.

## What counts as a vulnerability

The guarantees below are tested, and a way to break one of them is in scope:

- Lexical and HNSW snapshot loaders reject a payload above 64 MiB before reading its body, verify the SHA-256 digest before decoding, and throw `InvalidDataException` for corrupted or structurally invalid input. Any other exception type, a hang, or a crash on malformed snapshot bytes is a bug.
- Chunkers, queries, and the TREC readers raise only their documented exception types on arbitrary input.

## Out of scope

These are documented limitations, not vulnerabilities. See [known limitations](docs/limitations.md) for details.

- The snapshot digest is unkeyed. It detects accidental damage only, so authenticity, confidentiality, and total memory or time bounds for hostile snapshots are the caller's responsibility. Load snapshots from trusted sources.
- Metadata filters are search constraints and carry no authorization guarantee.
- Chunking preserves untrusted input verbatim. Sanitization and prompt-injection controls belong to the application.
- Embedding providers receive the text sent to them, and their privacy and resource limits depend on the provider.
