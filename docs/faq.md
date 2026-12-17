# Frequently asked questions

**Is LinuXSplit a Linux-only LiveSplit?**
No. It is its own timer with LiveSplit compatibility. Linux is the currently supported release platform; the
architecture is cross-platform, and other platforms follow when they are implemented and verified.

**Can I keep using my LiveSplit splits and layouts?**
Yes: open `.lss` files directly and import `.lsl` layouts. Saving writes formats LiveSplit reads.
See [livesplit-migration.md](livesplit-migration.md).

**Do ASL autosplitters work?**
Most do, unmodified, in an isolated process. Scripts that depend on LiveSplit component DLLs may not.
See [autosplitters.md](autosplitters.md).

**Is running an ASL script safe?**
ASL scripts are code. LinuXSplit isolates and restricts them and only lets them read game memory, but this is not a
complete sandbox. Only run scripts you trust.

**What is a visual autosplitter?**
Rules that recognise the game picture (from a capture card, window or screen), built without code. Useful for
consoles and games without memory autosplitters.

**Does LinuXSplit need the internet?**
No. Community content, the autosplitter database and community indexes are optional and only download when you ask.

**Does it change my firewall or need root?**
No. It shows firewall commands for dual-PC setups; you decide whether to run them.

**Where are my files?**
`~/.config/linuxsplit` and `~/.local/share/linuxsplit` ([installation.md](installation.md#your-data)).

**How do I connect a stream bot?**
Use the integration API or the LiveSplit Server ([integrations.md](integrations.md)).
