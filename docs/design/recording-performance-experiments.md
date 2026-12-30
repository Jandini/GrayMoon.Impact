# Recording performance investigation

Baseline: GrayMoon 93f7e9742928f914980b9dd9e30616a6b634f10f. Prior
parallel benchmark: Impact b82b5e8, run 52847738725.

The measured Ubuntu project-level improvement was 25.6% (1008.688 to
750.054 seconds). Windows parallel took 1625.694 seconds, with Worker test
execution alone taking 1468.6 seconds. No Windows serial control exists.

## Experiment 1: separate test execution from instrumentation overhead

Development harness only. It uses the production preparation/weaver once per
project, preserving private staged outputs, then restores an identical snapshot
at the same path for each measurement. Native runs remove only the collector
and weaving. Woven no-op keeps the woven IL and collector but empty probe bodies
(the JIT may inline/eliminate them). Baseline and candidate use the same IL,
site map and collector with session-boundary CPU, GC, allocation and peak
working-set measurements. All runs disable progress telemetry and intra-host
parallelism. Target SDK is pinned to 10.0.401. Native/no-op are single-run
screening controls; baseline/candidate are measured in ABBA order on one runner.
There is no public flag to produce a no-op index and the harness never publishes
an index or uses checkpoints.

Candidate: thread-local, bounded, direct-mapped cache of previously committed
(scope reference, probe ID) facts. Scope precedence remains group, originating
context or active case, then shared. A cache hit records nothing new; a miss
uses the unchanged locked path. The active case is read once with volatile
semantics. No speculative or cross-session entries. This is an experiment, not
a correctness claim; a lifecycle stress test and additional mutation evidence
are required before promotion.

Acceptance: same successful TRX row identities, multiplicities and outcomes;
same method names, counts, theory/uncertainty sets, sources and decoded
dependency postings across both baseline and candidate runs. Natural recording
variance is reported as unresolved rather than waived. Only report a candidate
speedup if equivalent; screen for at least 10% reduction in both matched pairs.
Two pairs are not a statistical guarantee. Replicate promising results on
additional runners and the user's machine. No-op and native timings quantify
combined effects, not isolated JIT behavior; CPU metrics describe testhost
only, excluding Git subprocesses and other descendants. No sampling profiler
is included in this first experiment.

## Follow-up

Use test TRX class timing distributions and OS tracing of Git, filesystem and
watchers to localize Windows costs. If probe costs dominate, stress-test the
candidate and profile alternative per-scope data structures. If native costs
dominate, evaluate sharding by test collection with complete discovery and
evidence-union validation, then measure project and intra-project scheduling.
Avoid promoting any change merely because it improves a synthetic workload.
