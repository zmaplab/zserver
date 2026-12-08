# Atomic publication design

## Candidate lifecycle

Read config and legacy adapter output, resolve unique IDs and globally unique Layer `Name` across groups, compile styles and filters, validate references/ownership/services/capabilities/required SourceInfo, then atomically exchange a complete immutable publication graph. A candidate failure disposes only candidate resources and leaves the active snapshot intact. An initial failure leaves the host unready.

## Request leases

Request/grain/background entry borrows one versioned snapshot and holds it through lookup, GetFeatureInfo or render and output lifetime. Resource leases use reference tracking or an equivalent deterministic ownership mechanism: publication releases its old owner reference on swap, and final disposal occurs after the last active request. Version and resource identity enter diagnostics and relevant cache identity. Avoid tying leases to an HTTP scope or rebuilding DI containers during refresh.

## Legacy group references and authorization boundary

The first version retains resolvable legacy JSON references: a globally unique
unqualified layer name resolves regardless of its resource group, including
ungrouped layers; an explicit `resourceGroup:layer` reference must match the
layer's actual group. A layer group may therefore contain resolvable members
from another group or without a group. Candidate validation rejects missing or
mismatched references and globally duplicate layer names, and the resulting
member keeps its actual resource group and resource identity.

Resolving or publishing such a reference is not an authorization decision.
The separately planned selection/auth work must authorize each requested target
and each expanded member using its own resource identity; group-level permission
cannot substitute for member permission. This snapshot contract does not claim
that cross-process Orleans identity propagation is already implemented.

## Coordination

`v2-styles` and `v2-sources` define candidate content, `v2-selection` consumes a pinned snapshot, `v2-render` closes leases after request resources. Test N→N+1 races, failed candidates and cancellation with deterministic synchronization; no retries or partial exposure that hide invalid config. Cross-process simultaneous cutover is an operations concern rather than an in-process transaction.
