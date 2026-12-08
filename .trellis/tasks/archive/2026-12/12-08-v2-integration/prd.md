# V2 protocol acceptance and operations

## Goal

Integrate the completed V2 first-version children into usable OGC/XYZ endpoints and an auditable deployment/rollback procedure.

## Requirements

- I1: Preserve WMS/WMTS/XYZ URLs and correct WMS GetMap/GetFeatureInfo, Capabilities, WMTS tile and XYZ responses; assert error payloads, not only success codes.
- I2: Test representative migration inputs and sample render pixels alongside cancellation, authorization, duplicate name/selection, refresh and capability failure scenarios.
- I3: Write an operations guide listing intentional changes (style publication, `Services` whitelist, global Layer names, source overrides, validation, auth), automatic versus manual config conversion, deployment checks and binary/config backup rollback.
- I4: Execute final whole-solution build/tests and record environmental prerequisites and unrun checks honestly. Review cross-child changes, perform a separate integration commit, and hand verification evidence to the parent for final archive.

## Acceptance Criteria

- [ ] Protocol tests assert response MIME, status/body and representative pixels for supported formats; denied/invalid requests do not leak data.
- [ ] Upgrade documentation has working old/new configuration examples, explicit breaking-change list and rollback sequence without requiring a runtime switch.
- [ ] Whole-solution build/tests and child review results are recorded; all children are committed/archived or residual gaps clearly block parent completion.

## Out of Scope

Producing MVT tiles, adding a new frontend app, or claiming external-provider tests passed without their services.
