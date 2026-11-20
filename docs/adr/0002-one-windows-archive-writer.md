# Give each Windows archive one writer

TeleVault runs the account runtimes, scheduler and HTTP adapter inside one backend. One SQLite writer commits each admitted batch with its eligible restart position, required work and notification records, so an account restart cannot skip accepted work between independent commits. The browser and later remote adapters call the same scoped operations. [Module interfaces](../specs/module-interfaces.md) · [Wayfinder decision](https://github.com/SapkaLabs/TeleVault/issues/16)
