# Feasibility report contract fixtures

These files are **copies** of the single source of truth in the sibling repository
`virtual-path-sim` (do not edit them here without syncing the upstream copy):

| Local file | Upstream source |
|---|---|
| `feasibility-report.v1.schema.json` | `virtual-path-sim/contracts/schemas/feasibility-report.v1.schema.json` |
| `examples/feasibility-report.json` | `virtual-path-sim/contracts/examples/feasibility-report.json` |

`FeasibilityTests` validates:
- the copied example against the copied JSON Schema (Draft 2020-12 subset used by the schema),
- `FeasibilityReport` deserialization/serialization round-trips (exact field names, no extras),
- every report produced by `FeasibilityValidator` and by `POST /api/v1/feasibility`.

To refresh after a contract change, recopy the two files from `virtual-path-sim/contracts/` and
re-run `dotnet run --project VirtualPathVision.Tests`. The upstream schema version is `1.0`.
