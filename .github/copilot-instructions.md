# Copilot Instructions

## Project Guidelines
- Use PascalCase for all class names.
- Use PascalCase for all function names.
- Use camelCase for function-scoped variables.
- Use `TEST_NAME` for static members and constants.

## Application Behavior
- When saving an adjusted expense, the persisted record must contain the final total including the adjustment; application startup must only load the saved final amount and must not recalculate or apply adjustments.
