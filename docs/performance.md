# Polytoria performance report

**14 December 2026** · Windows desktop · Baseline `661cbae5060c` · [Paired measurements](performance-samples.csv) · [Benchmark runner](Measure-Performance.ps1)

The combined Luau and rendering workload took **17.32 ms for ten updates and draws**, down from **41.43 ms**. Each update moved 512 parts and changed the color of another 512. The median speedup was 2.39×. Individual pairs ranged from 2.01× to 2.57×. Median managed allocations for that loop fell from 1,028,640 bytes to zero on the measured thread.

All **86 workloads** had a lower median time. **80** were faster in all 11 pairs and **42** reached at least 2×. Managed allocations fell in 69 workloads and stayed level in the other 17. Of the 69, 34 went from allocating to zero measured bytes. The sample file includes every process pair, including the seven individual comparisons in which the baseline was quicker.

## Selected results

| Workload | Before, ms | After, ms | Speedup | Time saved |
|---|---:|---:|---:|---:|
| 10 scripted updates and draws | 41.429 | 17.315 | 2.39× | 58.2% |
| 20 full color changes across 1,024 parts | 58.388 | 5.420 | 10.77× | 90.7% |
| 20 Luau environments opened and closed | 3.310 | 0.677 | 4.89× | 79.6% |
| 20,000 integer property writes from Luau | 2.861 | 1.631 | 1.75× | 43.0% |
| 20,000 part position reads from Luau | 13.566 | 3.572 | 3.80× | 73.7% |
| 100 traversals of 2,080 descendants | 6.205 | 2.451 | 2.53× | 60.5% |
| 25 bounds queries on 256 parts | 46.930 | 12.028 | 3.90× | 74.4% |
| 10 JSON saves of the 89-object model | 7.805 | 3.933 | 1.98× | 49.6% |
| 10 model loads with repeated links | 7.612 | 2.799 | 2.72× | 63.2% |
| 50,000 contact cycles | 12.778 | 6.799 | 1.88× | 46.8% |
| 20 server snapshot ticks for eight peers | 11.424 | 5.519 | 2.07× | 51.7% |
| 20 ownership evaluations for 512 bodies | 11.967 | 3.079 | 3.89× | 74.3% |

### Where the gains were smaller

- Global position writes from Luau improved by 6.5% in elapsed time. The new path avoids boxing, but moving a body still requires engine transform updates. Reads and local translations benefited more.
- Parsing model JSON took 9.5% less time. Reusing the parsed data when loading repeated links saved 63.2%. Those are separate workloads.
- Client uploads took 13.7% less time at the median and won 9 of 11 pairs. The clearer gain was in allocations, from 1,058,400 to 150,400 bytes per 100 flushes.
- A prototype that replaced individual MultiMesh writes with complete buffer uploads did not consistently improve the full draw workload. It also required extra storage, so this version retains individual writes.

The unusually large result for `luau.Missing` is a stress case. It asks for a new missing name on every lookup, forcing repeated reflection and cache growth on the baseline. The new index only contains exposed names. Use `luau.Read`, `luau.Write` and `luau.Method` to judge routine script access.

## How to read the measurements

Times are elapsed milliseconds for the **whole workload** named in each row. Each process runs two untimed warm-up calls and nine timed samples. It prints the median elapsed time and the median allocation count separately. The tables take the median of those process medians over **11 pairs of fresh processes**. The baseline ran first in odd pairs and the optimized build ran first in even pairs. The first member lookup test is one cold sample per process and includes first-use setup and JIT work.

**Speedup** divides baseline time by optimized time. A 2× result means half the elapsed time. **Wins** counts pairs in which the optimized time was lower. Small differences can reflect machine load, driver work and garbage collection. Workloads overlap and have different iteration counts, so adding them up would produce a misleading overall speedup.

**Bytes** are managed allocations on the calling thread from `GC.GetAllocatedBytesForCurrentThread`. They include returned objects and test scaffolding. Zero means no measured allocation on that thread in the median sample. The counts exclude native Godot and Luau storage, GPU memory and other threads. Reusable buffers trade some retained capacity for fewer allocations, so these numbers do not measure peak memory or resident memory.

The test machine ran Windows 11 build 26300, an AMD Ryzen 9 5900X with 24 logical processors and a GeForce RTX 4070 SUPER. Both projects used the same Godot 4.7.1 .NET executable, .NET SDK 10.0.401, .NET runtime 10.0.12 and optimized Debug builds with tiered compilation disabled. Debug includes Creator code and the test harness. Release exports exclude the harness.

The 77 CPU workloads ran headless in a fixed order. The nine rendering workloads ran separately in a 640 × 360 window on D3D12 Forward Mobile with VSync disabled. The two draw cases include `ForceDraw(false)` and `ForceSync()` with a current camera, a directional light and 1,024 anchored parts. The others measure update work without forcing a draw. The draw cases exclude frame presentation, the full engine loop and live players. **These results do not predict a game's FPS or network latency.**

## Measurements by area

[Rendering](#rendering) · [Luau calls and signals](#luau-calls-and-signals) · [Luau values and tables](#luau-values-and-tables) · [Data model and hierarchy](#data-model-and-hierarchy) · [Models and files](#models-and-files) · [Transforms and contacts](#transforms-and-contacts) · [Replication and players](#replication-and-players) · [Transform packets and motion](#transform-packets-and-motion)

The case names match the [paired samples](performance-samples.csv). Each byte count covers the same work as its corresponding time. In the Luau cases, a single script invocation can contain many loop iterations. The workload column counts the inner work.

### Rendering

The bridge combines edits to the same part in one pass. Stable tint changes write just the instance color. Changes to transparency, material, visibility or grouping still re-evaluate the batch. Moving a large static part invalidates its occluder. Chunk lists grow with the MultiMesh, and occlusion rebuilds reuse buffers. The shadow allocator skips sorting only if the existing lights win outright.

| Case | Workload | Before, ms | After, ms | Speedup | Wins | Managed bytes before → after |
|---|---|---:|---:|---:|---:|---:|
| `render.scripted` | 10 Luau updates, each moving 512 parts and tinting 512, with draw and sync | 41.4290 | 17.3153 | 2.39× | 11/11 | 1,028,640 → 0 |
| `render.draw` | 10 C# updates with the same 512/512 split, with draw and sync | 34.2651 | 14.3827 | 2.38× | 11/11 | 533,840 → 0 |
| `render.sparse` | 1,000 passes changing 8 of 1,024 parts | 22.7996 | 2.0465 | 11.14× | 11/11 | 256,000 → 0 |
| `render.recolor` | 20 passes recoloring 1,024 parts without changing opacity group | 58.3877 | 5.4195 | 10.77× | 11/11 | 655,360 → 0 |
| `render.move` | 20 passes moving all 1,024 parts | 53.3361 | 28.5305 | 1.87× | 11/11 | 1,475,040 → 0 |
| `render.recheck` | 20 full batch eligibility checks over 1,024 parts | 56.9948 | 22.8114 | 2.50× | 11/11 | 0 → 0 |
| `render.occluders` | 10 occlusion mesh rebuilds over 1,024 large bricks | 10.3413 | 3.8458 | 2.69× | 11/11 | 9,688,480 → 0 |
| `render.rebatch` | 2 remove and reinsert cycles over all 1,024 parts | 18.4885 | 7.5507 | 2.45× | 11/11 | 986,160 → 35,520 |
| `render.shadows` | 100 shadow budget updates over 512 point lights | 14.1011 | 10.2159 | 1.38× | 11/11 | 0 → 0 |

### Luau calls and signals

The member index stores declared names and aliases once per type and compatibility mode. Generated accessors move common values between C# and Luau directly. Small synchronous calls use stack storage. Script startup copies private enum templates, preserving separate writable tables for each script. Signals defer allocation until needed and dispatch typed single arguments directly.

| Case | Workload | Before, ms | After, ms | Speedup | Wins | Managed bytes before → after |
|---|---|---:|---:|---:|---:|---:|
| `luau.firstBinding` | 584 initial name queries across 73 types, including 536 matches | 153.0086 | 18.7749 | 8.15× | 11/11 | 30,449,056 → 7,354,056 |
| `luau.environment` | 20 environment setup, enum edit, and close cycles | 3.3103 | 0.6768 | 4.89× | 11/11 | 867,520 → 30,080 |
| `luau.idleUpdate` | 50,000 ticks without an `_Update` function | 4.5665 | 3.4153 | 1.34× | 11/11 | 2,800,000 → 0 |
| `luau.update` | 10,000 calls to a Luau `_Update` function with delta time | 2.5639 | 2.1737 | 1.18× | 10/11 | 560,000 → 0 |
| `luau.callback` | 5,000 four-argument callbacks including nil and multiple returns | 2.4634 | 1.7027 | 1.45× | 11/11 | 1,840,000 → 1,120,000 |
| `luau.Read` | 20,000 reads of `IntValue.Value` | 1.9204 | 1.3072 | 1.47× | 11/11 | 480,000 → 0 |
| `luau.Write` | 20,000 writes to `IntValue.Value` | 2.8612 | 1.6310 | 1.75× | 11/11 | 960,024 → 0 |
| `luau.Method` | 20,000 successful script `FindChild` calls | 8.4025 | 6.1204 | 1.37× | 10/11 | 3,360,000 → 0 |
| `luau.Children` | 10,000 `GetChildren()` calls with two children | 4.2669 | 3.2789 | 1.30× | 11/11 | 880,000 → 400,000 |
| `luau.ConnectSignal` | Register, deliver 2,000 property changes to Luau, and disconnect | 0.9496 | 0.7706 | 1.23× | 10/11 | 224,552 → 544 |
| `signal.one` | 200,000 single-argument signal fires to one managed listener | 2.7949 | 1.6791 | 1.66× | 11/11 | 12,800,000 → 0 |
| `signal.eight` | 50,000 single-argument signal fires to eight managed listeners | 5.5518 | 2.9212 | 1.90× | 11/11 | 25,600,000 → 0 |
| `luau.Missing` | 200 **previously unseen** member names per sample | 81.9727 | 0.0921 | 890.04× | 11/11 | 14,096,552 → 9,600 |

### Luau values and tables

Exact numeric constructors, component edits, and common operators use the tagged value directly. Other argument shapes still use the binder. Sequential table conversion has a fast path and keeps the sparse or mixed-key fallback. JSON parsing writes values from the parsed document straight to the VM.

| Case | Workload | Before, ms | After, ms | Speedup | Wins | Managed bytes before → after |
|---|---|---:|---:|---:|---:|---:|
| `luau.Vector` | 20,000 vector property reads, additions, and writes | 4.2391 | 3.4656 | 1.22× | 11/11 | 1,280,064 → 0 |
| `luau.Position` | 20,000 part position reads with a component access | 13.5665 | 3.5723 | 3.80× | 11/11 | 640,000 → 0 |
| `luau.Move` | 20,000 global position assignments on one part | 28.2199 | 26.3724 | 1.07× | 11/11 | 640,032 → 0 |
| `luau.ColorMath` | 10,000 color multiplies and component checks | 2.5029 | 1.4759 | 1.70× | 11/11 | 1,840,336 → 0 |
| `luau.Vector2Math` | 10,000 2D vector additions, multiplies, and component checks | 4.5841 | 2.6434 | 1.73× | 11/11 | 3,200,400 → 0 |
| `luau.QuaternionMath` | 10,000 quaternion products with component checks | 4.4306 | 3.1037 | 1.43× | 11/11 | 2,480,368 → 32 |
| `luau.InlineEdit` | 10,000 color component edits and checks | 2.9057 | 1.7551 | 1.66× | 11/11 | 1,920,336 → 0 |
| `luau.Construct` | 10,000 sets of Color, Vector2, and Quaternion constructors with component checks | 40.9134 | 8.5056 | 4.81× | 11/11 | 9,680,000 → 0 |
| `luau.Table` | 200 round trips of a 128-element table through `Shared` | 2.5561 | 1.6464 | 1.55× | 11/11 | 2,940,800 → 859,200 |
| `luau.Json` | 100 JSON parses with an object containing a 128-element array | 1.6785 | 1.3170 | 1.27× | 10/11 | 997,600 → 71,200 |

### Data model and hierarchy

The fixture has 32 folders with 64 values each. Path lookups use spans and existing name indexes. Duplicates retain first-match behavior. Traversals avoid per-node intermediate arrays. Returned snapshots keep their own storage, and unobserved signals do not allocate during object creation or cleanup.

| Case | Workload | Before, ms | After, ms | Speedup | Wins | Managed bytes before → after |
|---|---|---:|---:|---:|---:|---:|
| `tree.descendants` | 100 traversals returning 2,080 descendants | 6.2051 | 2.4506 | 2.53× | 11/11 | 16,895,200 → 1,666,400 |
| `tree.tagged` | 100 tag searches returning 128 matches each | 6.8545 | 1.2221 | 5.61× | 11/11 | 17,219,200 → 324,000 |
| `tree.missingTag` | 100 tag searches with no matches | 6.6879 | 1.0588 | 6.32× | 11/11 | 16,898,400 → 0 |
| `tree.classList` | 5,000 child lists by class name, 64 matches each | 4.0037 | 1.5770 | 2.54× | 11/11 | 11,080,000 → 2,680,000 |
| `tree.typedList` | 5,000 typed child lists, 64 matches each | 2.3204 | 1.7450 | 1.33× | 11/11 | 11,080,000 → 2,680,000 |
| `tree.firstClass` | 100,000 first-child lookups by class | 3.6330 | 0.7281 | 4.99× | 11/11 | 28,000,000 → 0 |
| `tree.typed` | 100,000 typed lookups for the 32nd folder | 7.9602 | 1.6821 | 4.73× | 11/11 | 0 → 0 |
| `tree.path` | 50,000 two-segment paths | 3.4106 | 2.4902 | 1.37× | 11/11 | 6,400,000 → 0 |
| `tree.networkPath` | 50,000 five-segment network paths | 7.1140 | 5.2346 | 1.36× | 11/11 | 13,600,000 → 0 |
| `tree.buildPath` | 50,000 network path strings | 5.4373 | 2.1745 | 2.50× | 11/11 | 14,400,000 → 5,600,000 |
| `tree.networkDescendants` | 100 network snapshots of the 2,080 descendants | 6.2735 | 1.8644 | 3.36× | 11/11 | 16,895,200 → 1,666,400 |
| `tree.replicate` | 100 replication snapshots of the same tree | 3.0236 | 1.8710 | 1.62× | 11/11 | 8,246,400 → 1,666,400 |
| `tree.lifecycle` | 10 cycles creating and deleting a folder with 100 values | 7.9110 | 4.7430 | 1.67× | 11/11 | 4,679,440 → 1,515,440 |

### Models and files

The main fixture is an 89-object model with 64 parts, eight folders, 16 values and a root referencing a descendant. Saving reuses property metadata and skips boxing defaults. Loading groups the JSON backing storage by property map. Linked files are parsed once per top-level load. Every occurrence still creates independent instances, and the next load sees edits.

| Case | Workload | Before, ms | After, ms | Speedup | Wins | Managed bytes before → after |
|---|---|---:|---:|---:|---:|---:|
| `model.save` | 20 model save structures built in memory | 8.9229 | 1.3291 | 6.71× | 11/11 | 3,099,840 → 1,525,600 |
| `model.json` | 10 saves to JSON, including building the structure | 7.8051 | 3.9333 | 1.98× | 11/11 | 3,526,000 → 2,740,080 |
| `model.compress` | 5 complete saves to Zstandard-compressed UTF-8 bytes | 4.1946 | 2.0800 | 2.02× | 11/11 | 2,613,160 → 959,760 |
| `model.decompress` | 100 calls returning decompressed model bytes | 1.4745 | 1.1350 | 1.30× | 11/11 | 16,789,600 → 8,397,600 |
| `model.parse` | 10 parses from UTF-8 into data records | 5.5850 | 5.0560 | 1.10× | 11/11 | 3,130,240 → 2,515,920 |
| `model.copy` | 500 copies of editable part properties | 0.9533 | 0.4217 | 2.26× | 11/11 | 392,000 → 0 |
| `model.clone` | 2 full model clones, reference checks, and deletions | 8.8511 | 6.9426 | 1.27× | 11/11 | 1,565,728 → 598,704 |
| `model.load` | 2 full loads from JSON with checks and deletions | 10.1488 | 7.8524 | 1.29× | 11/11 | 2,032,200 → 1,031,176 |
| `model.linked` | 10 loads of 24 linked rooms, each linking the same compressed leaf | 7.6125 | 2.7987 | 2.72× | 11/11 | 3,094,560 → 1,117,360 |

### Transforms and contacts

Global position reads use the scene transform for frozen bodies and the physics state for live bodies. Group bounds merge while walking the hierarchy. Local translations avoid repeated basis decomposition when scale is already applied. Contact handling avoids per-event collections and duplicate notifications. These tests time the data model’s handling of contacts, excluding the physics engine’s collision detection and solver.

| Case | Workload | Before, ms | After, ms | Speedup | Wins | Managed bytes before → after |
|---|---|---:|---:|---:|---:|---:|
| `transform.position` | 50,000 global position reads on an anchored child | 27.5028 | 3.9244 | 7.01× | 11/11 | 0 → 0 |
| `transform.localPosition` | 50,000 local position reads under a scaled parent | 30.6215 | 3.8223 | 8.01× | 11/11 | 0 → 0 |
| `transform.global` | 50,000 global transform reads including size | 27.1626 | 5.1150 | 5.31× | 11/11 | 0 → 0 |
| `transform.local` | 50,000 local transform reads including size | 29.4428 | 6.3927 | 4.61× | 11/11 | 0 → 0 |
| `transform.localMove` | 10,000 local translations under a rotated, scaled parent | 25.2207 | 12.9750 | 1.94× | 11/11 | 0 → 0 |
| `transform.bounds` | 10,000 rotated box bounds | 20.0057 | 9.7278 | 2.06× | 11/11 | 0 → 0 |
| `transform.wedge` | 10,000 rotated wedge bounds | 24.8675 | 14.7865 | 1.68× | 11/11 | 960,000 → 0 |
| `transform.groupBounds` | 25 bounding-box queries on a nested 256-part group | 46.9301 | 12.0285 | 3.90× | 11/11 | 4,674,800 → 0 |
| `physics.contact` | 50,000 contact cycles with two colliders per object and start/end listeners | 12.7784 | 6.7988 | 1.88× | 11/11 | 13,200,000 → 0 |
| `physics.touching` | 10,000 lists of 32 contacting bodies | 4.7452 | 2.8874 | 1.64× | 11/11 | 8,880,000 → 2,800,000 |

### Replication and players

The sending path groups updates in reusable storage and serializes just the populated portion of each buffer. Receivers reuse property metadata and boxed enum and Boolean values. Ownership checks skip distant candidates early and preserve the current owner’s retention radius. Network cases use an in-memory send queue with no live sockets. They measure local work and exclude transit time, loss and delivery.

| Case | Workload | Before, ms | After, ms | Speedup | Wins | Managed bytes before → after |
|---|---|---:|---:|---:|---:|---:|
| `net.snapshots` | 20 budgeted snapshot ticks for 256 parts and 8 peers | 11.4244 | 5.5186 | 2.07× | 11/11 | 2,179,680 → 318,720 |
| `net.upload` | 100 flushes of 24 moving and 8 resting parts | 0.8865 | 0.7652 | 1.16× | 9/11 | 1,058,400 → 150,400 |
| `net.groupProps` | 20 groupings of 2,048 property changes for 512 objects | 4.6521 | 1.2004 | 3.88× | 11/11 | 6,068,800 → 0 |
| `net.sendProps` | 20 batched sends of those changes with mixed recipients and delivery modes | 7.4515 | 3.6783 | 2.03× | 11/11 | 13,395,680 → 1,018,400 |
| `net.broadcastProps` | 20 reliable broadcasts of those changes with a common destination | 7.5055 | 2.3404 | 3.21× | 11/11 | 13,026,560 → 1,005,600 |
| `net.receiveProps` | 20 receives of 3 changes on 256 replicated parts, with alternating values | 1.4865 | 1.1797 | 1.26× | 10/11 | 2,048,480 → 1,597,920 |
| `net.replicatePart` | 2,000 builds of a part’s initial replicated property set | 5.5473 | 3.0657 | 1.81× | 11/11 | 6,720,000 → 3,696,000 |
| `net.applyPart` | 1,000 applications of a part’s full property set, bypassing sequence filtering | 3.7611 | 2.7163 | 1.38× | 11/11 | 1,648,000 → 744,000 |
| `players.count` | 50,000 counts of 24 ready players among 32 | 4.9514 | 1.3074 | 3.79× | 11/11 | 14,000,000 → 0 |
| `players.list` | 20,000 snapshots of the same ready players | 4.7712 | 2.6895 | 1.77× | 11/11 | 22,080,000 → 4,320,000 |
| `net.ownership` | 20 ownership evaluations over 512 bodies and 32 distant players | 11.9666 | 3.0787 | 3.89× | 11/11 | 30,240 → 0 |
| `net.ownershipDense` | 20 evaluations with players in the coarse bounds but outside the ownership radius | 11.9557 | 3.2574 | 3.67× | 11/11 | 30,240 → 0 |

### Transform packets and motion

Packed transforms keep the position and rotation together while queued. Packet reads and writes work directly on spans. The motion sampler discards expired samples together and avoids unnecessary spin or rotation work. The original wire format and trajectory outputs are checked separately.

| Case | Workload | Before, ms | After, ms | Speedup | Wins | Managed bytes before → after |
|---|---|---:|---:|---:|---:|---:|
| `net.encode64` | 100,000 quaternion encodes to 64 bits | 4.0875 | 1.2618 | 3.24× | 11/11 | 0 → 0 |
| `net.encode32` | 100,000 quaternion encodes to 32 bits | 4.0314 | 1.1590 | 3.48× | 11/11 | 0 → 0 |
| `net.decode64` | 100,000 quaternion decodes from 64 bits | 10.4955 | 2.6485 | 3.96× | 11/11 | 0 → 0 |
| `net.decode32` | 100,000 quaternion decodes from 32 bits | 10.4305 | 2.5178 | 4.14× | 11/11 | 0 → 0 |
| `net.writeEntry` | 100,000 fixed-width upload entry writes | 3.2148 | 1.3156 | 2.44× | 11/11 | 0 → 0 |
| `net.readEntry` | 100,000 fixed-width upload entry reads | 6.8914 | 4.6614 | 1.48× | 11/11 | 7,200,000 → 0 |
| `net.compact` | 100,000 compact entry size calculations and writes | 34.6059 | 18.7000 | 1.85× | 11/11 | 7,200,000 → 0 |
| `net.keepSample` | 10,000 updates of a two-sample motion history | 4.6975 | 3.0528 | 1.54× | 11/11 | 0 → 0 |
| `net.interpolate` | 20,000 linear interpolation steps without spin | 22.6299 | 11.9410 | 1.90× | 11/11 | 0 → 0 |
| `net.spin` | 20,000 interpolation steps with rotation and spin | 29.7696 | 21.4799 | 1.39× | 11/11 | 0 → 0 |

## Correctness checks

- **Rendering** — Checked live MultiMesh key, slot, transform, visibility and tint through moves, material changes, swaps, hiding and opacity changes. After the timed draws the viewport changed from red to blue at 511 of 3,600 grid points in every final run. Both versions also passed spot checks on Vulkan Forward+ and OpenGL Compatibility. The timing tables use D3D12 only. Earlier exploratory runs before the camera and light transforms were explicitly committed are excluded.
- **Scripting** — An independent comparison of 27,981 lookup signatures across 180 types matched the baseline, including compatibility aliases and overload order. The fixtures cover nil handling, conversion failures, UTF-8 strings, nested and sparse tables, callback stack cleanup, signal removal during dispatch and fresh enum tables in each script. A separate seeded Luau check compared the printed types and values of 49,267 results across the two builds. All 2,060 output blocks matched. This extra check covered numeric limits, invalid assignments, vector, color and quaternion math, nested data and name lookups. It ran outside the timed suites.
- **Data model** — Checked duplicate names, reparenting, hidden subtrees, snapshot order, cloned references, independent mutable particle colors, linked model edits, and nested transforms. Every CPU process produced identical model JSON. The compressed data round-tripped to the same bytes.
- **Replication** — Matched the existing wire representations for 32-bit and 64-bit quaternion packing, fixed and compact transform packets, and ordered property batches. Checked upload budgets, duplicate or older updates, delivery modes and queued RPC payloads. A 210-frame motion sequence had the same digest in both builds.
- **Builds and tests** — Normal Debug and the client, Creator and mobile `ExportRelease` configurations compiled. Mobile was a build check on this host. All 18 in-engine tests and 46 of 47 managed tests passed. The archived original suite passed 28 of 29. Both failed [`Test_HttpURLPass`](../Polytoria.Tests/DatamodelServiceTest.cs#L36) because DNS returned a socket exception for `0.0.0.0.nip.io`. Both versions also logged an unavailable profanity-list download during in-engine tests. HTTP and filtering behavior were left unchanged.

| Output | SHA-256 |
|---|---|
| Saved model JSON | `DE33D1B01E6248910F343E7A0BAE6EA5383878D00F34E09187B46F3485B1EA81` |
| Interpolated motion | `7F8359810BE01C0452E4B9997BF2F8D7086ADD3B9D31C8449BADBA6C732460BE` |
| Script lookup comparison | `470A2A9AEDD591E0755DA7BAA5EF62358F4F80DA0BA4F8A72911A47E14C77EB9` |

## Reproduce the comparison

Use PowerShell 7.3 or later from the repository root. Start with the project's Godot dependencies and imported assets available. Set `$godot` to a Godot 4.7.1 .NET **console** executable. These commands create a fresh baseline folder under the ignored `temp` directory. They copy the identical benchmark entry point and fixtures to the baseline. The production implementation comes from the archived commit.

```powershell
$ErrorActionPreference = 'Stop'
$godot = (Get-Command Godot_v4.7.1-stable_mono_win64_console.exe).Source
$base = (New-Item -ItemType Directory -Path "temp/perf/baseline-$(Get-Date -Format yyyyMMdd-HHmmss)").FullName
git archive --format=tar --output="$base/source.tar" 661cbae5060c11a4e9dbd8d3db8a333961a97985
if ($LASTEXITCODE) { throw 'git archive failed' }
tar -xf "$base/source.tar" -C $base
if ($LASTEXITCODE) { throw 'archive extraction failed' }

$original = Join-Path $base Polytoria
Copy-Item Polytoria/scripts/datamodeltest/*.cs "$original/scripts/datamodeltest/"
New-Item -ItemType Directory -Path "$original/.godot" | Out-Null
foreach ($item in 'imported','uid_cache.bin','global_script_class_cache.cfg','.gdignore') {
    Copy-Item -Recurse -LiteralPath "Polytoria/.godot/$item" -Destination "$original/.godot/"
}

foreach ($project in $original,'Polytoria') {
    dotnet build "$project/Polytoria.csproj" -c Debug -t:Rebuild -p:Optimize=true -p:UseSharedCompilation=false -p:RunAnalyzers=false -p:NuGetAudit=false
    if ($LASTEXITCODE) { throw "Build failed for $project" }
}
./docs/Measure-Performance.ps1 -Godot $godot -BaselineProject $original -Rounds 11
```

The runner writes raw Godot output, `samples.csv` and `summary.csv` to the printed directory. Use `-Suite cpu` without a display or `-Suite render` for the graphical cases. Keep the window visible and avoid competing builds. The runner compares harness hashes, engine and driver identifiers, workloads, iteration counts and the fixtures’ output checks across runs.

For a quick single-suite investigation, run `& $godot --path Polytoria --headless -rmswignore -dmtest -benchmark runtime`. Other headless suite names are `tree`, `model`, `transforms`, `physics`, `network` and `players`. Use the combined run for comparison with the published numbers. Single-suite timings can differ because engine state and first-use costs depend on workload order.

Restore the ordinary developer build with `dotnet build Polytoria/Polytoria.csproj -c Debug -t:Rebuild`. Run the managed suite with `dotnet test --project Polytoria.Tests` and the in-engine suite with `& $godot --headless --path Polytoria -rmswignore -dmtest -proj ../dm-tests`.
