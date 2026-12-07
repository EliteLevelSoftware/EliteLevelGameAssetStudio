# Legal and safety

EliteLevel Game Asset Studio is for people who already have a legal copy of a game and a dump or folder they are allowed to possess. It is not a ripping, key-distribution, or circumvention product.

- The source image or folder is opened read-only. Export writes only to a folder you choose.
- The product does not dump encrypted discs, derive disc keys, download keys, or ship exploits.
- No encryption keys and no game content are bundled, in the repository, the installers, the plugins, or the tests. Tests that read a real game are skipped until you point an environment variable at your own copy.
- PlayStation 3 paths such as `EBOOT.BIN`, `PS3_UPDATE`, and `LICDIR` are skipped by the default export. An explicit option can copy those bytes out unchanged. That is a copy, not a decryption.
- Xbox and Xbox 360 images are read through EliteLevel Discfolio's core. Retail executables are not decrypted. A plaintext XEX2 header may be read for a title id only.
- Nintendo Switch containers are mounted through Discfolio's reader. NCA contents stay encrypted unless you point Game Asset Studio at your own `prod.keys` (Settings, `--keys`, `EGAS_KEYS`, or `~/.switch/prod.keys`). Only that path is stored. The keys are read to open files you already have and are never copied, logged or uploaded.
- Plugins receive a read-only file tree. They do not receive key material. Community plugins stay disabled until you enable them, and a plugin runs with the same rights as the app.
- Sony, Microsoft, Nintendo, Blizzard Entertainment, Disney, Eurocom, and other names are trademarks of their owners. Elite Level Software is not affiliated with them.

Bug reports that ask for keys, circumvention, or copyrighted test files will be closed. Those files are not accepted in pull requests.
