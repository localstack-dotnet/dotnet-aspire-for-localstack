# Vision

Date: 2026-12-22

**The same AppHost and the same application code run on a local emulator or on real AWS and Azure by
changing one setting, and with the emulator on, nothing silently reaches the real cloud.**

## Who it is for

Developers who build cloud applications with Aspire, in C#, TypeScript or Go, and want to run and test
them on their own machine. They keep their AWS and Azure resource declarations and their normal SDK
clients. The emulator can be LocalStack or Floci.

## What done means

Every row of the [feature table](feature-table.md) is proven on each backend it names, or the
maintainer has dropped it.

## What it is not

- Not an emulator. Which services exist, and how well they work, is up to LocalStack and Floci.
- Not a second way to declare cloud resources. Aspire, its AWS integration and its Azure integration
  own those.
- Not a change to the application. An application needs no emulator branch and no special client.
- Not defined by its examples. The playground shows the packages and never sets their scope.

## How it is used

- Every design, plan and brief starts with the bold sentence above, word for word, and names the rows
  of the feature table it serves.
- A new capability that serves no row starts only when the maintainer decides so.
- What a plan leaves out or postpones is written in it.
- Only the maintainer changes this page.
