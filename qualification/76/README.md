# Shared diagnostic budget across restarts

This supplements the Windows bench runs for [#76](https://github.com/SapkaLabs/TeleVault/issues/76). On PCMAIN Windows 11 Pro x64 build 26300.9974, the exact diagnostic probe crossed its scaled 49,152-byte budget across two launches. Source `9652833ec3abea4a0abfd4205e824059848522a9`, probe ZIP SHA-256 `709606c7eb1ddd6f9745454e75bb64867290b4f8b77ac2c4ebc1ba4fee68ee4f`.

The first launch wrote 15,837 bytes. The test added six synthetic 4 KB log segments with modification times two hours earlier, ordered one minute apart. They were younger than the seven-day expiry limit. The directory held 39,927 bytes before the second run. The second launch would have crossed the limit without eviction. It measured a 36,215-byte peak during its write loop and retained 35,640 bytes after drain. Only the oldest five seeded segments were evicted. The newest of the seeded segments and the final record from each actual launch survived. [Measurements](restart-pressure.json)

To reproduce, verify the ZIP, extract it to a fresh directory and run `DiagnosticWriterProbe.exe restart-first` with a new scratch log directory. Seed files `televault.2001-01-01-00-00-00.01.log` through `televault.2001-01-01-00-00-00.06.log` with one synthetic JSON record and roughly 4 KB per file. Set their modification times two hours before the test, one minute apart in ascending order. Run the same verified executable with `restart-repeat` and the same log directory. Measure the active file and `televault.*.log` segments and inspect the seeded sequence.

## Deployment inventory

The qualified standalone ZIP is 28,783,003 bytes and its extracted output totals 79,224,740 bytes. Its runtime configuration requests the x64 .NET 11.0.0 shared runtime. It bundles IKVM runtime and Java classes as managed dependencies. The build uses IKVM.Maven.Sdk 1.12.2 and JSpecify 1.0.0 alongside Apache Log4j 2.26.1 API, core, and JSON template layout. It ran with the isolated .NET SDK and no separately installed Java runtime was required. [IKVM 8.16.3 release](https://github.com/ikvmnet/ikvm/releases/tag/8.16.3) · [Log4j runtime modules and notices](https://github.com/apache/logging-log4j2/tree/rel/2.26.1)

IKVM includes components subject to GPL-2.0 with the Classpath exception, including portions of `IKVM.Java.dll`. If the integrated release includes this candidate, inventory its runtime artifacts and include their exact notices and matching source alongside the release. IKVM 8.16.3 resolves to `0ba72f4545e40138ebf378f7abd56b89a60f179b`, with OpenJDK pinned at `5c75a45a66cc5be500bda366c6f0812e9cd17aed`. Keep the submodule revisions and build instructions when archiving the sources. [Pinned IKVM license](https://github.com/ikvmnet/ikvm/blob/0ba72f4545e40138ebf378f7abd56b89a60f179b/LICENSE.md) · [Pinned OpenJDK source](https://github.com/ikvmnet/jdk8u/tree/5c75a45a66cc5be500bda366c6f0812e9cd17aed)

The actual UTC midnight run on OPERON-BENCH remains pending.
