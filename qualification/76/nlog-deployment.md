# Diagnostic probe deployment inventory

The exact Windows 11 x64 probe used in #76 contains 92 files and occupies 29,123,984 bytes compressed and 80,166,854 bytes extracted. The source is `a95fc58883652942f3dd92cfc7c548f0d4da8c90`. The ZIP SHA-256 is `c04ded5a5d96a0ae2adc6b5c6cb375f21d88f04015096930a473675d51f5d7ad`. [File and build input hashes](nlog-deployment-inventory.json)

On PCMAIN Windows 11 Pro x64 build 26300.9974, I verified all 92 extracted file hashes before launching the probe. I cleared Java environment variables and restricted the process PATH to the standard Windows directories. The apphost trace confirmed `Microsoft.NETCore.App` 11.0.0 through the isolated `DOTNET_ROOT_X64`. The probe wrote and verified 21 level-filtered records and stopped in 16 ms. The probe needs the x64 .NET 11 runtime. Its packaged IKVM image supplies Java support without an external JRE.

| Dependency | Observed package | Source and notice reference |
| --- | --- | --- |
| NLog | 6.2.2 | [Pinned BSD-3-Clause license](https://github.com/NLog/NLog/blob/d9ebf823ee8ba54977c336709928a96ea58c6259/LICENSE.txt) |
| Apache Log4j API, Core and JSON Template Layout | Maven 2.26.1, confirmed by the original JAR manifests. IKVM output declares assembly version 2.26.0.0. | The input JARs carry `META-INF/LICENSE` and `META-INF/NOTICE`. [Apache source and binary distributions](https://logging.apache.org/log4j/2.x/download.cgi) |
| JSpecify | Maven 1.0.0, confirmed by the original JAR manifest | [Pinned Apache-2.0 license](https://github.com/jspecify/jspecify/blob/v1.0.0/LICENSE) |
| IKVM runtime and Windows x64 image | 8.16.3 | The ZIP includes `ikvm/win-x64/LICENSE.md`, `THIRD_PARTY_README` and `TRADEMARK`. The license identifies GPL-2.0 with the Classpath exception for some components, including `IKVM.Java.dll`. [Pinned IKVM license](https://github.com/ikvmnet/ikvm/blob/0ba72f4545e40138ebf378f7abd56b89a60f179b/LICENSE.md) · [Pinned OpenJDK source](https://github.com/ikvmnet/jdk8u/tree/5c75a45a66cc5be500bda366c6f0812e9cd17aed) |
| IKVM.ByteCode | 9.3.13 | MIT license packaged with the NuGet input. [Pinned source](https://github.com/ikvmnet/ikvm-bytecode/tree/77b0b95f128236bb6dd8c2b5fe1eb9f6b2f506c7) |
| Microsoft.Extensions.DependencyModel and System.Data.Odbc | NuGet 8.0.2 and 8.0.0, respectively | Both NuGet packages declare MIT and carry `LICENSE.TXT` and `THIRD-PARTY-NOTICES.TXT`. [DependencyModel source](https://github.com/dotnet/runtime/tree/81cabf2857a01351e5ab578947c7403a5b128ad1) · [ODBC source](https://github.com/dotnet/runtime/tree/5535e31a712343a63f5d7d796cd874e563e5ac14) |

IKVM.Maven.Sdk 1.12.2 produces the managed Maven assemblies during the build. The build tool itself does not ship in the probe ZIP. The integrated release needs a fresh inventory, the matching notices, and the matching source distribution for the included IKVM/OpenJDK components. The probe ZIP already carries the IKVM image notices listed above. The remaining notices are available from the pinned sources and input packages.
