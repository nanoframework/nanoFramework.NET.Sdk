# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

The source of truth for build commands, architecture and conventions is `.github/copilot-instructions.md`. Edit that file, not this one, when those change.

@.github/copilot-instructions.md

## Smoke test native-method limitation

The `SmokeTest` library intentionally includes native methods to validate metadata and PR content, but no corresponding native implementation is registered in the virtual nanoCLR or target firmware. Keep these methods in the fixture, but do not run smoke-test paths that invoke them; they will fail. SDK packaging, PE/resource checks, and managed-only smoke-test paths remain valid.

## Additional references

- `SDK naming.md` and `SDK props and targets renaming.md` document naming decisions for the SDK's properties and targets.
