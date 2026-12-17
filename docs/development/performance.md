# Performance measurements

## Method
- **Desktop:** `linuxsplit --benchmark [seconds] [result.json] [styled]` runs the real app in an isolated, temporary
  configuration with synthetic splits (12 segments × 50 attempts; large histories 80×1500 and 200×20000). Run it
  inside a virtual compositor so nothing touches the user's session:
  `dbus-run-session -- kwin_wayland --virtual --xwayland --width 1280 --height 900 --exit-with-session <script>`.
  Each scenario settles for 1 s and is measured for 10 s. The figures are the process CPU (all threads, % of one
  core), resident memory, managed allocations, layout evaluations and renders per second, the average render time
  and UI latency (a background job posted every 100 ms). The compositor and GPU are not included. `styled` runs only
  the idle, active and styled scenarios; `soak` runs the long-running test described under Stage F.6 for the given
  number of seconds in total.
- **Web snapshots:** `LinuxSplit.Probe style-bench` builds the browser snapshot of the default layout and of a fully
  styled one 2000 times (after 200 warm-up builds, timer running) and reports size and median/p95 build time.
- Machine: Intel i7-8700K (12 logical CPUs), CachyOS, .NET 10.0.14, Release builds. Runs vary by a few percent of CPU
  and by up to ~2 ms of render time between identical runs; compare several runs before calling something a change.

## Stage E (2026-12-10)
Plain layout, same scenarios as Stage D (run `stage-d2` vs `stage-e2`):

| Scenario | Stage D: CPU / render ms | Stage E: CPU / render ms |
|---|---|---|
| Idle | 1.7 % / – | 1.8 % / – |
| Timer running | 22.4 % / 1.34 | 28.0 % / 1.59 (another run: 23.4 % / 1.16) |
| Layout Editor open, static | 5.4 % / – | 8.9 % / – (a run before: 3.7 %) |
| Layout Editor open, timer running | 14.4 % / 1.41 | 16.2 % / 2.48 (a run before: 14.5 % / 1.42) |
| 3 web displays, timer running | 14.4 % / 1.32; 94.8 KiB/s | 13.4 % / 1.08; 98.5 KiB/s |
| Reset with 80×1500 / 200×20000 history | 77 / 1,447 ms | 78 / 981 ms |

The spread between Stage E runs is as large as the difference to Stage D, so no regression of the plain layout is
claimed or ruled out beyond that noise. Static content still uses no CPU for rendering (0 renders/s while idle and in
the static editor).

Styled layout (outlines, shadows, a 512×512 background image, alternating rows, three custom columns with labels,
two-row information components, borders, spacing, delta-coloured timer background, a Sound Effects component), timer
running:

| | CPU | Render ms | Renders/s | Allocations |
|---|---|---|---|---|
| Before the outline cache | 60.4 % | 11.53 | 25.4 (frames dropped) | 27.1 MB/s |
| With the outline cache | 25.4 % | 2.41 | 29.3 | 22.0 MB/s |
| … without text outlines | 13.4 % | 1.98 | 29.3 | 19.5 MB/s |
| … without the background image | 21.0 % | 2.27 | 29.3 | 22.0 MB/s |

Text outlines were built from the glyphs of every text on every frame. Their geometry is now cached by text, font,
size and width (at most 512 entries); only the changing timer text is rebuilt (about 30 builds/s). Outlines remain
the most expensive styling feature. The image is decoded once and costs about 4 % CPU to draw at 30 frames/s.

Web snapshots (`style-bench`, two runs): default layout 4,354 bytes, 238–241 µs median build; styled 5,913 bytes,
326–385 µs. The browser draws images on a CSS layer (decoded once), outlines with `-webkit-text-stroke` (no filters),
and has no render loop of its own for static content.

Sound Effects: a timer command returns in under 100 ms while a slow (300 ms) output is busy, tested in
`sound-self-test`; requests use one slot, so a burst of 51 played at most 3.

## Stage F.3 (2026-12-11): native text and brush caches
**Profiling evidence.** The native renderer created (shaped) every cell's text twice per frame, once to measure
the columns and once to place it, plus new brushes for every cell, although nearly every text and colour was the
same as in the previous frame. The browser display was audited too: it already reuses its DOM (structure key),
changes only styles that differ and skips identical snapshots; the only waste found was a hidden page (background
tab, OBS source not shown) that kept redrawing. It now stops while hidden (F.2 commit; probe: 0 redraws while
hidden, 30.0/s at real speed when shown again).

**Change.** Shaped texts, brushes and text outlines are kept in bounded two-generation caches (`RenderCache`):
at most 2 × 1024 texts, 2 × 512 outlines and 2 × 256 brushes. When the new generation is full it becomes the old
one and the previous old one is dropped; an entry used again moves back. The key holds every input (text, font
family, weight, style, size, colours), so a changed setting can never reuse a stale entry. Trimmed texts (with "…")
are not cached; shadows use their own cached copy in the shadow colour instead of recolouring the shared text.
Nothing about what is drawn changes: the self-test checks that a frame from a warm cache is pixel-identical to one
from an empty cache, that an unchanged frame shapes no text, that colour changes are drawn at once and that the
caches stay within their bounds while the timer runs.

**Measured** (`linuxsplit --benchmark 15 result.json styled`, virtual KWin 1920×1080, two alternating rounds of the
binary before the change and after it; 30 frames/s):

| Scenario | Render ms before → after | Allocations MB/s before → after | Gen 0 GCs/min before → after | CPU % before → after |
| --- | --- | --- | --- | --- |
| Default layout, timer running | 1.20, 1.32 → 0.58, 0.65 | 9.6 → 4.3 | 100 → 40 | 18.1, 20.1 → 15.7, 16.2 |
| Styled layout (outlines, shadows, image) | 2.40, 2.62 → 1.87, 4.27* | 23.0 → 13.8–14.3 | 231 → 136–143 | 24.7, 26.4 → 28.7*, 25.3 |
| Styled, no outlines | 2.15, 2.13 → 1.32, 1.46 | 20.4 → 12.4 | 207 → 119–123 | 14.3, 14.3 → 11.3, 12.0 |
| Styled, no background image | 2.38, 5.66* → 1.57, 1.64 | 23.0 → 14.3 | 230 → 143 | 21.8, 29.3* → 19.1, 20.3 |

\* single outlier runs (both binaries show one); the allocation and GC figures, which are not affected by
scheduling noise, fell by 38–55 % in every running scenario. Idle (timer stopped) is unchanged: 0 renders, ~1.2 % CPU,
39 KiB/s. New counter in the benchmark output: `textLayoutsPerRender` (after: 1.0 for the default layout, the
changing timer digits; 0.9–1.9 styled).

**Not changed:** the remaining 4.3 MB/s while running comes mostly from layout evaluation (new rows and cells per
tick); it is short-lived gen-0 garbage and was not optimised without a measured cost to users.

## Stage F.4 (2026-12-11): background image blur
Blurred once per image and blur value, on a downscaled copy (working sigma at most 1.5 px), then cached (2 × 4
entries) and reused every frame. Measured in the desktop self-test (headless renderer, 1920×1080 image): ImageBlur
0.1: 64 ms, 0.5: 31 ms, 1.0: 10 ms, once per change; no blur work while the timer runs (checked by counter). Browser
displays load the app's blurred PNG once; the page itself does no blur work.

## Stage F.6 (2026-12-11): large histories, resource figures and long-running test
**Large-history regression found and fixed.** Every timer snapshot (one per frame while running, and one per web
update) counted the finished attempts across the whole attempt history. With 200 segments × 20,000 attempts that
took 0.46–0.73 ms per snapshot instead of the 0.12 ms recorded when generated comparisons were added. The count is
now kept until the run data changes, like the total playtime. Probe `comparisons-self-test`, three runs each, same
machine and day:

| 200 × 20,000 (80 × 1,500) | Recorded at the time | Reference build a316c5e today | Before the fix | After the fix |
| --- | --- | --- | --- | --- |
| Cached snapshot | 0.12 ms (0.1 ms) | 0.59 ms (0.13 ms) | 0.46–0.73 ms (0.12–0.14 ms) | 0.05–0.10 ms (0.08–0.11 ms) |
| All generators, both methods | 6.6 s (308 ms) | 7.6–9.5 s (356–384 ms) | 7.7–7.8 s (358–442 ms) | 7.2–7.6 s (349–412 ms) |
| Clean Sum of Best scan | 2.1 s (32 ms) | 2.8–3.2 s (22–30 ms) | 2.5–2.7 s (23–31 ms) | 2.3–2.7 s (24–41 ms) |
| Delete 2,000 (150) attempts | 0.65 s (47 ms) | 0.57–0.64 s (35–43 ms) | 0.55–0.58 s (40–47 ms) | 0.51–0.59 s (35–40 ms) |

The generator code has not changed since the reference build; it is as slow there today, so the difference from
6.6 s and 308 ms is the machine's state, not a regression. The snapshot was already slow in the reference build
(it is not a Stage F change). The probe now fails if a cached snapshot with 20,000 attempts costs more than twice the
80 × 1,500 one plus 0.1 ms (before the fix: 0.57 vs 0.12 ms, failed; after: passes).

**Full benchmark** (`--benchmark 15`, virtual KWin 1920×1080, 2026-12-11). The machine was not idle: a game client
used about 1.4 cores and OBS and a browser were running, so CPU % and render times are higher than in quiet runs.
Under the same load, alternating with the binary from before Stage F.3 (two rounds each), the current build renders
the default layout in 1.27–1.46 ms instead of 3.7–4.2 ms and the styled layout in 4.3–6.5 ms instead of 8.5–10.8 ms;
allocations and garbage collections are exactly the Stage F.3 figures (4.2 instead of 9.4 MB/s and 40 instead of 100
gen-0 collections per minute running; 13.7 instead of 22 MB/s styled), which load does not affect.

| Scenario | CPU % (loaded machine) | Resident MiB | Managed MiB | Alloc MB/s | Gen 0 / min | Frames/s | UI delay max ms |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Idle, timer stopped | 4.7 | 239 | 8 | 0.04 | 0 | 0 | 0.3 |
| Timer running | 31.5 | 269 | 14 | 4.2 | 40 | 29.1 | 4.0 |
| Styled layout, running | 66.3 | 280 | 20 | 13.7 | 139 | 28.6 | 7.9 |
| Layout Editor open, static | 3.2 | 295 | 21 | 0.04 | 0 | 0 | 0.6 |
| Layout Editor open, running | 31.0 | 312 | 25 | 5.6 | 56 | 38.9 (both views) | 18.0 |
| 3 web displays, running | 29.1 | 339 | 26 | 6.5 | 64 | 29.1 | 3.8 |
| 80 × 1,500, running | 23.1 | 361 | 33 | 10.6 | 103 | 28.4 | 5.4 |
| 200 × 20,000, running | 22.4 | 2,003 | 201 | 16.9 | 167 | 27.5 | 6.2 |

- Web displays: 14.5 messages/s and 102.6 KiB/s in total for three clients at 30 frames/s (messages are sent only
  when something changed).
- Large histories: reset with saving 52 ms (80 × 1,500) and 1.27 s (200 × 20,000; 3.6 s to the first frame);
  switching to a generated comparison the first time after a reset 0.3–117 ms and 0.3 ms–4.8 s (Best Segments is the
  slowest); switching back to a calculated one 0.3–0.5 ms. The 200 × 20,000 file is 303 MB, larger than a splits
  file may be (64 MB), so it is applied from memory; its 2 GB resident memory is the run itself (201 MiB managed)
  plus the editor's and history's copies.

**Long-running test** (`--benchmark 3600 result.json soak`, virtual KWin, temporary data). The styled layout (outlines,
shadows, background image, Sound Effects on silent output), three connected web displays and the timer always
cycling: a split every 0.5 s, a skipped and undone split, a pause and a comparison switch in every attempt; every
tenth attempt reset with saving (the history grew from 301 to 353 attempts). Every minute the Layout Editor was opened
and closed and one web client reconnected. One sample a minute after a full garbage collection. 60 minutes, 536
attempts, 60 editor windows, 59 reconnects:

| Measure | Minute 1 | Minutes 20–40 | Minutes 40–60 | Result |
| --- | --- | --- | --- | --- |
| Managed memory | 15.0 MiB | 14.4–16.4 MiB | 14.2–15.9 MiB | flat (+0.07 MiB middle → last third) |
| Resident memory | 299 MiB | 395–404 MiB | 394–411 MiB | settles by minute ~17, then flat (+3.3 MiB) |
| Open files | 242 | 245 | 245 | flat |
| Threads | 22 | 21–23 | 21–23 | flat |
| Render caches (texts / outlines / brushes) | | at most 1,331 / 657 / 19 | | within 2,048 / 1,024 / 512 |
| Frames/s, web messages/s, web KiB/s | | 25.5–26.2, 14.5–14.9, 185–195 | | steady |
| GC per minute (gen 0 / 1 / 2) | | 198–204 / 187–198 / 9–12 | | steady |
| UI delay (worst per minute) | | median 12 ms, worst 37 ms | | no trend |

How the resident memory was checked: the rise in the first quarter of an hour is native memory settling, not a leak.
Separate 15–30 minute runs: without any Layout Editor windows it settles at about +30 MiB; with a window every 30 s
(60 windows) it settles by minute 17 and stays at 388–395 MiB for the last 13 minutes (26 more windows) — a leak per
window would have kept adding; with glibc's `malloc_trim` before each sample (`LINUXSPLIT_SOAK_TRIM=1`) it settles
about 60 MiB lower (~330 MiB), so part of the plateau is freed memory the C allocator keeps for reuse. An earlier
60-minute run with a window every five minutes approached the same level more slowly (336 → 388 MiB); its check
(first sample after 6 minutes against the end) was wrong for that shape and was replaced by the middle-third/last-third
comparison. Not measured: GPU memory, the compositor, OBS's own use, and real hardware outside a virtual session.

**Also bounded:** decoded background images were kept per file path without a limit; now at most 2 × 8 (self-test:
24 different files keep at most 16).

**Observed, not changed:** with the styled layout and three web displays almost every gen-0 collection is also a
gen-1 collection (about 200 per minute each). They are short (UI delay stays low) and the profile does not show a
user-visible cost; without a measured problem this was left for later analysis.


## Stage G.2 (2026-12-11): large-history responsiveness
Synthetic run of 200 segments × 20,000 attempts (4 million history entries, a 300 MB splits file), beside the probe's
moderate 80 × 1,500 run. The machine was loaded during all runs (a game client, OBS, a
browser; load average 3–13), so single figures vary by about ±30 %; before/after pairs differ by far more.

**Where the time went** (probe `large-history-profile`, which times each part on its own). Before:

- every reset ran LiveSplit's whole-history check (`FixSplits`: 0.55–0.8 s), and the first timer update after it
  regenerated the shown comparison;
- the Sum of Best on every update after a split recalculated its combined-segment search (75–135 ms);
- Best Split Times, Median, Average and PB Chance did more work than needed (sorting all entries, dictionary lookups);
- the recovery copy after each reset cloned the whole run while holding the timer (about 1 s; commands, which read
  the clock inside the timer, and the screen waited), then built the file as an XML tree in memory (6–8 s, gigabytes
  of short-lived objects) while holding the settings lock, so a comparison switch waited for the whole write.

**Changes** (results identical to LiveSplit's; see "Verification" below):

- Reset: once the history has passed the full check, later resets check only the attempt they add and the attempts
  a new PB imports, plus everything removed in the process (LiveSplit's full check runs on the first reset after
  opening, after edits and whenever the incremental check cannot prove its result).
- The combined-segment part of the Sum of Best is kept per history version (Best Segments also uses it).
- Best Split Times walks each segment once; Average and Median drop entries whose weight is exactly zero before
  sorting (they cannot change the result); Balanced PB looks up its targets by binary search; PB Chance merges
  neighbouring histories in one pass.
- Saving writes the file as it is produced (the same bytes; probe check against the old writer). The recovery copy
  takes each segment's history as a flat array, one segment at a time (the timer is held for a few milliseconds per
  segment, and the copy starts over if a reset happens in between), and has its own lock.
- Commands take their time before waiting for the timer (see CHANGELOG: a split during the copy could be recorded up to
  a second late).

**Engine and file figures** (probe, 200 × 20,000):

| Operation | Before | After |
| --- | --- | --- |
| Reset with saving (first after opening: full check) | 0.55–0.8 s | 0.46–0.61 s |
| Reset with saving (later resets) | 0.55–0.8 s | 3.6–6.7 ms |
| Reset without saving | 0.55–0.8 s | 1.6–2.1 ms |
| Split | 0.1 ms | 0.06–0.1 ms |
| Timer update after a split (Sum of Best) | ~100 ms | 0.1–0.7 ms |
| Cached timer update | 0.05–0.10 ms | 0.04–0.09 ms |
| Generate Best Segments | (part of Sum of Best) | 81–170 ms (once per history version) |
| Generate Best Split Times | 450–525 ms | 123–232 ms |
| Generate Median Segments | 570–870 ms | 220–300 ms |
| Generate Average Segments | 430–760 ms | 223–486 ms |
| Generate Worst Segments / Balanced PB | 0.58 s / 0.7–1.1 s | unchanged (0.52–0.6 s / 0.7–0.98 s) |
| PB Chance, first after a reset | ~0.75 s | 0.6–0.65 s (then 1.1 ms per frame while shown) |
| Save the 300 MB file | 5.8–8.2 s | 1.7 s |

**In the application** (`--benchmark 15`, virtual KWin 1920×1080, after the changes; same session as the build before
the recovery-copy changes). "To frame" includes drawing the first frame afterwards:

| 200 × 20,000 (80 × 1,500) | Before G.2 (F.6) | Engine changes only | After G.2 |
| --- | --- | --- | --- |
| First reset after opening, to frame | 1.27 s, 3.6 s (52 ms) | 0.78 s, 1.2 s (31 ms, 120 ms) | 0.62 s, 1.28 s (38 ms, 89 ms) |
| Later reset, to frame | (as above) | 4.2 ms, 1.9 s (1 ms, 103 ms) | 3.9 ms, 0.49 s (1.4 ms, 54 ms) |
| Split, to frame | — | 0.05 ms, 0.3 ms | 0.06 ms, 0.4 ms (0.06 ms, 1.7 ms) |
| Start + reset without saving, to frame | — | 1.7 ms, 1.3 s | 21 ms, 0.44 s (0.5 ms, 41 ms) |
| First switch to Best Segments | up to 4.8 s | 8.8 s | 0.4 ms (0.3 ms) |
| First switch to the slowest (Balanced PB) | (Best Segments was slowest) | 0.82 s | 0.81 s (80 ms) |
| Running afterwards: CPU, resident, alloc | 22 %, 2,003 MiB, 16.9 MB/s | 91 %, 3,445 MiB, 333 MB/s | 38 %, 805 MiB, 46 MB/s |

The "engine changes only" column shows why the recovery copy had to change: with faster resets the measurement
started while the recovery write was still running, and the write's memory use and locks dominated. After G.2 the
allocation while running at 200 × 20,000 is still higher than at 80 × 1,500 (10.7 MB/s) because the recovery write
of the 300 MB file (about 2–5 s in the background) falls into the measured 15 s; the timer itself allocates the same
47 KiB per frame at both sizes (probe: default layout 0.07 ms per frame).

**Targets** (Stage G): command acknowledgement under 100 ms — met (split 0.06 ms; reset 4 ms, except the first
reset after opening the extreme run, 0.6 s); timer window after a reset under 200 ms — met at 80 × 1,500 (54–89 ms),
not at 200 × 20,000 (0.49 s for later resets, 1.28 s for the first); no multi-second freezes — the longest is now
1.28 s (first reset of the extreme run), before 8.8 s; cached update about 0.1 ms — met; normal histories — the
"timer running" scenario is unchanged (4.3 MB/s, 40 gen-0 collections per minute, as in F.6).

**Remaining costs, not changed:** the comparison shown is regenerated on the first update after a reset (Average
0.22–0.49 s, Balanced PB up to 1 s at 200 × 20,000), and PB Chance needs 0.6 s once per reset when shown. Moving
these off the user interface would need a background calculation with versioned inputs, cancellation and a
"calculating" state in every component that shows comparison times. Because only histories far beyond real ones
reach these figures (the 80 × 1,500 run stays under 0.2 s), this was not started; it is the next step if a real
history needs it. Worst Segments is unchanged and Balanced PB only got the binary search above.

**Verification:** a scratch harness compiles LiveSplit's own Sum of Best, Sum of Worst, comparison generators and
FixSplits (MIT, copied, not committed) and compares them with LinuXSplit's on random runs: 20,000 runs (2.78 million
comparisons) and 40 large runs (2,500–13,000 attempts): 0 differences. The incremental reset is compared with the full
check on random sessions (resets with and without saving, PBs, skipped and undone splits, pauses, game time set
backwards, missing times, negative offsets, deleted attempts, edited golds, edits between attempts), and every kept value (Sum of Best, generated comparisons)
with a fresh calculation after every command: 30,000 sessions, 896,291 resets, 0 differences (probe
`maintenance-fuzz`; 400 sessions run in every self-test).

## Stage G.3 (2026-12-11): garbage collection, allocations and memory
**New benchmark figures** (every scenario): collections per minute for each generation, total GC pause per minute
(`GC.GetTotalPauseDuration`) and the longest pause, collections by generation and reason (the runtime's GC events,
read in-process with an `EventListener`), what the last ephemeral collection promoted, allocation by source (layout
evaluation, building the drawing, rest of the UI thread, other threads), frame build time and frame interval (median,
95th percentile, maximum, late frames), PSS and USS from `/proc/self/smaps_rollup`, and thread count.
`LINUXSPLIT_BENCH_ALLOCATION_TYPES=1` adds sampled allocations by type (about one sample per 100 KB; the sampling
itself allocates, so it is off for normal figures).

**Why almost every collection is generation 1.** All collections are triggered by small allocations (no induced,
low-memory or large-object collections; nothing in the application calls `GC.Collect` outside tests and the
benchmark's one collection before each scenario). Each generation-0 collection (about every 6 MB allocated)
promoted 1.5–2.4 MB, about a third of what was allocated since the previous one, which is more than generation 1's
small budget, so the next collection includes generation 1. Experiments with parts switched off (temporary builds,
styled layout, timer running):

| Experiment | Alloc MB/s | Collections/min (gen 0 / gen 1) | Promoted per collection | GC pause per minute |
| --- | --- | --- | --- | --- |
| Everything on | 13.9 | 139 / 139 | 1.8–1.9 MB | 2.2–2.7 s |
| Layout not re-evaluated (drawing on) | 1.6 | 15 / 15 | 2.4 MB | 0.33–0.42 s |
| Nothing drawn (evaluation on) | 4.3 | 40 / 40 | 0.27 MB | 0.07–0.10 s |

So the layout evaluation's objects die young (little is promoted when nothing is drawn); what survives a collection
is the drawing side: Avalonia's retained drawing data of the frames in flight and newly shaped texts. Generation-1
collections are not expensive in themselves (2 ms each with nothing drawn); the pause depends on how much survives and
on the machine's load (the same collection took 4–19 ms between runs with a game running). Not changed: the runtime's
GC settings, and no forced collections or memory trimming.

**Allocation reduced:** auto-fill split lists evaluated the whole layout up to about eight times a frame to find how
many rows fit; the search now evaluates only the list being sized, and the other components are taken from the
first evaluation (identical output, probe check over 400+ layouts, heights and positions against the full method):

| Timer running (virtual KWin, loaded machine) | Before | After |
| --- | --- | --- |
| Default layout: allocation, of which layout evaluation | 4.28 MB/s, 1.15 MB/s | 4.08 MB/s, 0.91 MB/s |
| Default layout: collections/min (gen 0 / 1 / 2), pause per minute | 39.8 / 23.9 / 0, 0.58–0.66 s | 39.8 / 23.9 / 0, 0.62 s |
| Styled layout: allocation, of which layout evaluation | 13.9 MB/s, 4.07 MB/s | 13.1 MB/s, 3.00 MB/s |
| Styled layout: collections/min (gen 0 / 1 / 2), pause per minute | 139 / 120–139 / 4–5, 0.7–2.7 s (load-dependent) | 131 / 131 / 0, 2.0 s |
| Styled layout: frame build median / p95 | 6.3–7.2 / 12–17 ms | 5.7 / 12.7 ms |

The largest remaining source is building the drawing (2.8 MB/s default, 9.3 MB/s styled: text shaping of changed texts
and Avalonia's drawing records), which needs changes to how the timer view is drawn (for example drawing unchanged
components once instead of every frame). Not attempted in this stage. An attempt to give live timer texts their own
small cache was measured and reverted: the decimals (".00"–".99") recur every second and are reused from the main
cache, and a smaller cache made more texts, not fewer.

**Memory beyond the resident size** (same runs): PSS 136 MiB idle, 160 MiB running, 169–178 MiB styled; USS 128, 152 and
163–170 MiB. The resident size (240, 270 and 283–290 MiB) also counts about 110 MiB of shared pages (the runtime, Skia,
fonts and graphics libraries), which other processes use too. Managed memory 9–22 MiB. 17–20 threads.

**Frames** (timer running, 30 frames/s setting, loaded machine): interval median 34.4–34.8 ms, 95th percentile
35.2–40 ms, worst 57–63 ms (one missed frame), 2–10 late frames per 15 s.

## Stage G.5 (2026-12-11): final measurements

**Method.** `--benchmark 10` in a virtual KWin (1920×1080), temporary data, on the user's desktop machine with their
applications left running (a browser, a chat client, OBS idle; load average 1.0–4.2 during the runs). Same-load
alternation: the last Stage F build (d2f3e4c) and this build ran alternately, three rounds each (before, after,
before, after, …). CI jobs ran on the same machine during rounds 1 and 2; round 3 had no CI and is shown. The same
build's CPU varied by up to 2× between rounds (for example the styled layout at 42 %, 63 % and 92 % for one build),
so CPU differences smaller than that are not claimed. Allocation, GC counts, memory and the timed operations are
stable between rounds. Frame figures are for the timer window only; the compositor and GPU are not measured, and
nothing here says anything about real GPUs or OBS.

**Scenarios added for G.5** (`Benchmark.cs`): timer paused; Detailed Timer, Graph, five custom columns, Subsplits
with every section expanded (24 segments in 4 sections, section timer); the Layout Editor's simulated Running state
(a frozen clock: drawn once, then static) and its "Show on timer window" preview with the timer running; audio
playback through the real process output with a stand-in player (a script that reads the file and waits 0.3 s, so no
sound reaches the computer's outputs; 3 sounds per attempt); frequent resets (start, two splits, reset with saving,
every second, 80×1500); comparison switching every 0.5 s while running (80×1500); saving large splits; web snapshot
size and build time; drawing cache entries.

**All scenarios (this build, round 3).** CPU is % of one core (all threads); FPS is timer-window frames per second
(30 FPS setting; the editor scenarios include its preview); "late frames" are intervals above 1.5 × the median.

| Scenario | CPU % | RSS / PSS MiB | Managed MiB | Alloc MB/s | GC/min gen0/1/2 | GC pause ms/min | FPS | Frame build ms med/p95/max | Late frames | UI latency max ms | Cache entries (texts/outlines/brushes/images) |
|---|---|---|---|---|---|---|---|---|---|---|---|
| idle (timer stopped) | 7.7 | 240 / 136 | 8.5 | 0.1 | 0/0/0 | 0 | 0 | -/-/- | - | 0.25 | 39/0/3/0 |
| active (timer running) | 42.4 | 269 / 159 | 14.2 | 4.0 | 36/12/0 | 480 | 29.1 | 1.764/3.95/22.61 | 1 | 23.08 | 361/0/5/0 |
| styled layout (Stage E), timer running | 91.3 | 282 / 172 | 14.9 | 12.6 | 132/126/6 | 2224 | 28.5 | 5.935/10.46/33 | 6 | 7.03 | 950/350/13/1 |
| styled layout without text outlines, timer running | 42.8 | 285 / 174 | 18.7 | 10.8 | 108/102/0 | 1902 | 28.6 | 4.736/7.717/26.87 | 4 | 0.07 | 1322/350/13/1 |
| styled layout without background image, timer running | 80.9 | 292 / 181 | 21.5 | 12.7 | 125/125/0 | 2190 | 28.7 | 5.708/21.939/35.08 | 2 | 0.19 | 1130/584/13/0 |
| timer paused | 1.7 | 290 / 179 | 13.4 | 0.0 | 0/0/0 | 0 | 0 | -/-/- | - | 0.16 | 1134/584/14/0 |
| Detailed Timer added, timer running | 26.2 | 299 / 188 | 18.3 | 5.6 | 54/48/0 | 808 | 29 | 2.131/3.479/23.33 | 0 | 18.12 | 1492/584/16/0 |
| Graph added, timer running | 29.4 | 310 / 199 | 19.3 | 4.6 | 42/24/0 | 537 | 28.9 | 1.652/2.479/16.11 | 0 | 2.94 | 1617/584/21/0 |
| custom columns (5) on the splits, timer running | 28.1 | 315 / 204 | 22.6 | 8.7 | 84/78/0 | 1550 | 28.7 | 3.753/6.629/34.62 | 2 | 0.05 | 1054/584/21/0 |
| Subsplits, all sections expanded, timer running | 24.0 | 315 / 204 | 15 | 9.5 | 95/48/0 | 949 | 28.3 | 2.202/3.292/17.17 | 0 | 13.41 | 1304/584/24/0 |
| layout editor open, static | 3.6 | 326 / 214 | 19.7 | 0.1 | 0/0/0 | 0 | 0 | -/-/- | - | 0.06 | 1306/584/24/0 |
| layout editor open, timer running | 32.8 | 333 / 222 | 28 | 5.3 | 48/42/0 | 869 | 38.9 | 1.814/3.369/31.82 | 1 | 3.53 | 1418/584/24/0 |
| layout editor open, simulated Running state (frozen clock) | 1.6 | 333 / 221 | 19.7 | 0.1 | 0/0/0 | 0 | 0 | -/-/- | - | 0.12 | 1421/584/24/0 |
| layout editor open, preview on the timer window, timer running | 32.0 | 336 / 224 | 28.1 | 5.3 | 48/42/0 | 780 | 38.9 | 1.835/2.731/18.39 | 0 | 18.92 | 1476/584/24/0 |
| audio playback (sound on start, split and reset; stand-in player) | 29.9 | 341 / 230 | 23.2 | 3.8 | 36/30/0 | 643 | 23.5 | 1.836/2.958/39.96 | 6 | 3.08 | 1061/584/24/0 |
| 3 web displays connected, timer running | 39.5 | 365 / 249 | 21.9 | 7.2 | 72/54/0 | 754 | 29.2 | 1.711/2.901/15.42 | 0 | 3.01 | 1181/584/24/0 |
| large history 80×1500, timer running | 22.5 | 369 / 253 | 27.8 | 9.6 | 96/48/0 | 805 | 28.4 | 1.942/2.909/13.13 | 0 | 4.07 | 1275/584/24/0 |
| frequent resets (start, 2 splits, reset every second), 80×1500 | 39.1 | 390 / 273 | 29.1 | 24.4 | 250/65/6 | 915 | 24.6 | 1.893/2.878/11.29 | 16 | 65.57 | 1425/584/24/0 |
| comparison switching (every 0.5 s, timer running), 80×1500 | 31.1 | 384 / 268 | 34.7 | 12.3 | 120/18/0 | 955 | 29.6 | 1.97/3.313/10.09 | 3 | 17.2 | 1247/584/25/0 |
| large history 200×20000, timer running | 25.3 | 821 / 705 | 200.8 | 15.8 | 155/60/0 | 1078 | 27.6 | 2.038/3.11/10.93 | 0 | 5.02 | 1375/584/25/0 |

**Responsiveness (this build; rounds 1–3).**

| Operation | 80 × 1,500 | 200 × 20,000 |
| --- | --- | --- |
| First reset after opening, to the next frame | 64 ms (before G: 180 ms) | 0.73 s (before G: 3.9 s) |
| Later reset (command / to frame) | 0.8 ms / 32 ms | 2.3 ms / 0.34 s |
| Frequent resets with saving (command median / max; to frame median / max) | 2.2–2.6 ms / 10.8 ms; 57–68 ms / 120 ms | – |
| Start, split (command median; to frame median) | 0.2–0.4 ms, 0.06–0.08 ms; 0.6–1.2 ms, 0.8–0.9 ms | split to frame 0.3 ms |
| Comparison switch, first time (slowest: Balanced PB) | 64 ms stopped, 130–147 ms running (before G: Best Segments 239 ms stopped) | 0.73 s stopped (before G: Best Segments 4.9 s) |
| Comparison switch, cached | 1.2–1.3 ms median, ≤ 1.8 ms | 0.3 ms |
| Save Splits (UI thread) | 45 ms (9.1 MiB) | 1.56 s (303 MiB) |

Comparisons are complete when the switch returns (they are computed synchronously, then cached per run version); the
times above are until the next frame shows them. Saving runs on the UI thread, so a 303 MiB file blocks the window
for about 1.6 s (recorded as a limitation; typical files are far smaller).

**Web displays (3 displays, 30 FPS, timer running):** 14.4 messages/s, 171 KiB/s; full snapshots of 15.8 KiB
(active layout), 17.5 KiB (Classic) and 11.8 KiB (Minimal timer), built and serialised in 0.7–1.1 ms (median,
p95 ≤ 1.7 ms). The before build sent 104 KiB/s at the same message rate: the difference is the timer's recent events
list in each snapshot (at most 64 events), which is fuller in this benchmark because more commands run before the web
scenario (1.5 KiB → 5.2 KiB per snapshot); the other parts of the snapshots have the same size. Sending only
the events a display needs would cut most of it; not changed in Stage G.

**Before (Stage F, d2f3e4c) and after, round 3** (CPU % / RSS MiB / allocation MB/s / gen-0 GCs per minute / average
render ms; see the note on CPU above):

| Scenario | Before | After |
|---|---|---|
| idle (timer stopped) | 5.9 / 239 / 0.0 / 0 / 0 | 7.7 / 240 / 0.1 / 0 / 0 |
| active (timer running) | 39.3 / 269 / 4.2 / 42 / 2.263 | 42.4 / 269 / 4.0 / 36 / 2.175 |
| styled layout (Stage E), timer running | 92.0 / 280 / 13.7 / 143 / 6.565 | 91.3 / 282 / 12.6 / 132 / 6.908 |
| styled layout without text outlines, timer running | 41.5 / 285 / 11.9 / 119 / 5.372 | 42.8 / 285 / 10.8 / 108 / 5.609 |
| styled layout without background image, timer running | 58.4 / 292 / 13.7 / 137 / 5.123 | 80.9 / 292 / 12.7 / 125 / 6.981 |
| layout editor open, static | 6.0 / 296 / 0.0 / 0 / 0 | 3.6 / 326 / 0.1 / 0 / 0 |
| layout editor open, timer running | 32.9 / 309 / 5.6 / 54 / 2.184 | 32.8 / 333 / 5.3 / 48 / 2.193 |
| 3 web displays connected, timer running | 42.6 / 328 / 6.6 / 66 / 2.017 | 39.5 / 365 / 7.2 / 72 / 1.948 |
| large history 80×1500, timer running | 22.4 / 379 / 10.7 / 107 / 2.488 | 22.5 / 369 / 9.6 / 96 / 2.192 |
| large history 200×20000, timer running | 25.2 / 2349 / 16.7 / 166 / 2.178 | 25.3 / 821 / 15.8 / 155 / 2.216 |

Stable improvements: 5–10 % less allocation and 7–14 % fewer gen-0 collections in the running scenarios except the
web one (G.3; the web scenario allocates 9 % more because of the larger snapshots explained above), the
large-history figures above (G.2), and 1.5 GiB less resident memory while running with a 200×20,000 history (2,349 →
821 MiB, G.2: no full copy of the run per recovery save). Resident memory in the other scenarios is the same within
±10 MiB, except the editor and web scenarios (+24–37 MiB), which in this build run after more scenarios (more drawing
caches filled and more native memory kept; the caches are bounded: at most 1,492 texts, 584 outlines, 25 brushes).

**Not reached / bottlenecks** (unchanged from G.3): drawing allocates 2.8–9.3 MB/s and drives most collections; the
fully styled layout (text outlines) costs the most CPU; the first frame after a reset with a 200 × 20,000 history
still takes 0.34–0.73 s (comparisons are recomputed on the UI thread).

**Long-running test (60 minutes, this build; same procedure as Stage F.6).** Virtual KWin, temporary data; styled
layout, three connected web displays, the timer always cycling; the Layout Editor opened and closed every minute, a
web client reconnected every minute. 20:24–21:24, load average 1.5–2.2. 535 attempts (history 301 → 353), 60 editor
windows, 59 reconnects; exit 0.

| Measure | Minute 1 | Minutes 20–40 | Minutes 40–60 | Result |
| --- | --- | --- | --- | --- |
| Managed memory | 8.9 MiB | 14.2–15.2 MiB | 14.0–15.1 MiB | flat (−0.16 MiB middle → last third) |
| Resident memory | 254 MiB | 402–417 MiB | 407–417 MiB | settles, then flat (+3.6 MiB middle → last third) |
| Open files / threads | 245 / 23 | 248–249 / 22–24 | 248–249 / 22–24 | flat |
| Drawing caches (texts / outlines / brushes) | | at most 1,290 / 641 / 19 | at most 1,300 / 627 / 19 | bounded |
| Frames/s, web messages/s, web KiB/s | | 25.7–26.0, 14.5–14.7, 190–192 | 25.7–26.0, 14.5–14.7, 190–193 | steady |
| GC per minute (gen 0 / 1 / 2) | | 188–191 / 180–185 / 9–11 | 188–190 / 180–185 / 8–11 | steady |
| UI delay (worst per minute) | | median 9.3 ms over the run, worst 46 ms | | no trend |

Compared with the Stage F.6 run: the same plateau (395–411 MiB then) and the same flat managed memory; gen-0/1
collections per minute 4–6 % lower.

## Modern UI milestone (2026-12-12): comparison with Stage G

**Method.** Same machine and method as Stage G.5: `--benchmark 10` in a virtual KWin (1920×1080), temporary data,
the owner's desktop applications running (browser, Steam, chat client; load average 9.6–25 during the runs, higher
than in Stage G.5). Same-load alternation of the Stage G build (fccd001, built from a clean export) and this build,
two rounds each (G, new, G, new). Window opening uses the new `LINUXSPLIT_GUI_TEST_ONLY=windowperf` mode, added to
both builds unchanged (it uses only window constructors that exist in both), 1920×1080 at 100 %.

**Timer (benchmark scenarios, median of 2 rounds; Stage G → this build).** The milestone changed no timer, layout or
drawing code, and the figures agree: allocation, garbage collections and render times are equal within run-to-run
noise in every scenario. CPU varied by up to 2× between rounds of the *same* build again, so no CPU change is
claimed in either direction.

| Scenario | Alloc MB/s | Gen-0 GC/min | Render ms avg | RSS MiB |
|---|---|---|---|---|
| idle (timer stopped) | 0.1 → 0.1 | 0 → 0 | – | 242 → 241 |
| active (timer running) | 4.0 → 4.0 | 36 → 36 | 3.00 → 2.58 | 270 → 271 |
| styled layout (Stage E), timer running | 11.2 → 12.9 ¹ | 110 → 132 ¹ | 7.89 → 7.89 | 281 → 284 |
| styled layout without text outlines | 11.1 → 11.0 | 108 → 107 | 7.78 → 7.35 | 286 → 286 |
| Detailed Timer added | 5.8 → 5.7 | 54 → 54 | 2.39 → 3.28 | 299 → 297 |
| layout editor open, timer running | 5.4 → 5.4 | 48 → 48 | 2.70 → 2.69 | 343 → 343 |
| 3 web displays connected | 7.2 → 7.3 | 71 → 72 | 2.26 → 2.18 | 367 → 362 |
| large history 80×1500, timer running | 9.8 → 9.8 | 95 → 95 | 2.81 → 2.66 | 371 → 367 |
| frequent resets, 80×1500 | 24.8 → 24.9 | 248 → 246 | 2.35 → 2.45 | 388 → 379 |
| comparison switching, 80×1500 | 12.5 → 12.7 | 119 → 122 | 2.91 → 2.24 | 379 → 375 |
| large history 200×20000, timer running | 16.1 → 16.3 | 155 → 159 | 2.58 → 1.99 | 802 → 843 |

¹ One Stage G round drew fewer frames (9.4 MB/s, 89 GCs/min); the other Stage G round (13.0 MB/s) and all three
Stage G.5 rounds (12.95–13.2 MB/s, 131 GCs/min) match this build.

Timed operations (Stage G → this build): 80×1500 first reset to frame 108 → 75 ms, later reset 41 → 43 ms, split to
frame 0.25 → 0.25 ms, save 75 → 57 ms; 200×20000 first reset to frame 1.05 → 1.26 s, later reset 0.61 → 0.65 s,
save 1.86 → 2.01 s. Both builds were slower here than in Stage G.5 (0.73 s first reset), consistent with the
higher machine load; the differences between the two builds are within that variation.

**Window opening (time from creating the window to its first drawn frame, 30 openings each after a warm-up;
allocation per opening; Stage G → this build).**

| Window | First frame median | First frame max | Managed allocation per opening |
|---|---|---|---|
| Settings | 34 → 56 ms | 214 → 295 ms | 2.11 → 3.84 MiB |
| Edit Splits | 28 → 52 ms | 210 → 179 ms | 5.17 → 7.68 MiB |
| Run History | 31 → 47 ms | 199 → 255 ms | 5.04 → 6.73 MiB |
| Layout Editor | 68 → 114 ms | 339 → 307 ms | 9.30 → 11.26 MiB |
| Community Content | 69 → 80 ms | 94 → 138 ms | 2.64 → 3.21 MiB |
| Autosplitter Settings | 77 → 89 ms | 131 → 137 ms | 3.03 → 3.68 MiB |
| Autosplitter Mode | 104 → 141 ms | 153 → 202 ms | 4.57 → 5.70 MiB |
| Web Displays | 142 → 76 ms | 189 → 155 ms | 5.69 → 3.36 MiB |
| Layouts & Backups | 31 → 64 ms | 105 → 118 ms | 2.06 → 2.76 MiB |

Medians varied by 2–3× between two shorter runs (12 openings) of the same build, but the 30-opening runs and the
allocation figures (stable to ±0.1 MiB) agree: the redesigned windows build more controls (panels, headers, icons,
search boxes, badges) and open about 10–45 ms later at the median; the slowest openings stay around 0.3 s in both
builds. Web Displays opens faster and allocates less (cause not investigated). No window stays in memory after
closing: managed memory after 270 openings and full collections was +0.6 MiB (Stage G) and +1.3 MiB (this build)
above the starting point (+0.1–0.2 MiB after 108 openings). A kept-alive window would retain megabytes per opening
(each opening allocates 2–11 MiB), so neither build keeps closed windows.
Recorded in the roadmap backlog; not optimised in this milestone (opening a window is not on the timing path).

## Native storage: SQLite library (2026-12-12)

`LinuxSplit.Probe storage-benchmark 30x1500 80x1500 200x20000 100x17400 250x35000 500x35000`:

- **Machine:** Intel Core i7-8700K (12 logical CPUs), .NET 10.0.14, SQLite 3.54.0 (bundled e_sqlite3), files on the
  same disk.
- **Data:** synthetic runs (15 % of attempts finished, both timing methods).
- **Settings:** the product's durability settings (WAL, `synchronous=FULL`).
- **Timings:** milliseconds, medians of 3 for the smaller sizes and single runs for the largest. "Next attempt" adds
  one attempt that reaches every segment, then saves: `.lss` rewrites the whole file, the library inserts only the
  new rows.

| Size | History rows | `.lss` size | `.lss` save | `.lss` load | Library size | Import | Library load | Next attempt: `.lss` save | Next attempt: library save (rows) |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 30×1500 | 25,126 | 3.5 MB | 33 | 145 | 0.7 MB | 146 | 57 | 37 | 6.4 (32) |
| 80×1500 | 68,230 | 9.1 MB | 82 | 330 | 1.5 MB | 285 | 67 | 134 | 3.5 (82) |
| 100×17400 (≈1M rows) | 992,178 | 132.4 MB | 599 | over the 64 MB limit | 21.3 MB | 1,830 | 872 | 555 | 17 (102) |
| 200×20000 | 2,287,837 | 302.7 MB | 1,202 | over the 64 MB limit | 48.7 MB | 3,843 | 1,927 | 1,358 | 36 (202) |
| 250×35000 (≈5M rows) | 5,018,827 | 663.9 MB | 2,634 | over the 64 MB limit | 107.4 MB | 8,639 | 4,224 | 2,623 | 80 (252) |
| 500×35000 (≈10M rows) | 10,028,212 | 1,321.7 MB | 5,257 | over the 64 MB limit | 216.7 MB | 17,768 | 8,401 | 5,237 | 148 (502) |

Findings:

- **Disk:** the library is 5–6× smaller than the same splits as `.lss`.
- **Saving after an attempt:** 3.5–148 ms in the library, against 37–5,237 ms for rewriting the `.lss`. The library's
  cost still grows with the history size, because each segment's history is hashed to find what changed (that is
  CPU only; no unchanged rows are written).
- **Loading:** a library load is 2.5–5× faster than an `.lss` load where `.lss` can load at all.
- **`.lss` read limit (existing):** LinuXSplit refuses to read `.lss` files over 64 MB (`LssFile.MaxChars`, a guard
  against oversized XML). It can write larger ones, which it then cannot open again. The same applies to
  `recovery.lss`. This is not new in this milestone; it is listed in known-limitations.md. The library has no such
  limit.
- **Import** is a one-time cost (one transaction).
- **Memory:** not compared here. Both backends load the whole run into the same in-memory model (the engine needs it),
  so memory in use while timing is the same.

The first version of the incremental save rebuilt the whole history to compute the duplicate-detection hash
(200×20000: 619 ms, 10M rows: 2,183 ms). It now hashes the save copy's arrays directly, giving the figures above.

## Native storage DB-J (2026-12-16): large histories, on demand

Measured with `LinuxSplit.Probe dbj-bench` (one operation per process, so each reports its own time and peak memory).
Raw results were kept until this section was written.

- **Machine:** the same as above (Intel Core i7-8700K, 12 logical CPUs, .NET 10.0.14, bundled SQLite). Files on an
  SSD (btrfs); `/tmp` is a RAM disk here and was not used for these files.
- **Load:** the machine was busy throughout (load average 9–27, recorded per dataset). Timings vary by up to 2×
  between identical runs on this machine, so only differences far larger than that are claimed. Memory figures do not
  depend on load.
- **Product settings:** WAL with `synchronous=FULL`; nothing tuned for the benchmark. No collection or memory
  trimming is forced.
- **Memory:** `peak RSS` is the process's peak resident memory (VmHWM), including the .NET runtime (about 40 MiB for an
  empty process). `peak managed` (DB-J re-measurement only) is the managed heap, sampled every 10 ms without forcing
  a collection, so it includes garbage not yet collected.
- **Data:** synthetic runs from `ScaleData` (realistic segment times, resets, skips, both timing methods), seed 7.
- **Repetitions:** medians of 5 runs for A and B, of 3 runs for D1, C, D5 and D10, and single runs for E25 and the
  imports (ranges in the raw data).

### Datasets

| Set | Segments × attempts | History rows | `.lss` | Library |
|---|---|---:|---:|---:|
| A | 30 × 1,500 | 18,978 | 2.7 MB | 0.6 MB |
| B | 80 × 20,000 | 687,167 | 93 MB | 16.5 MB |
| D1 | 100 × 23,000 | 1,012,488 | 136 MB | 24 MB |
| C | 100 × 100,000 | 4,404,419 | 594 MB | 108 MB |
| D5 | 100 × 114,000 | 5,017,876 | 677 MB | 123 MB |
| D10 | 100 × 228,000 | 10,018,284 | 1.36 GB | 248 MB |
| E25 | 100 × 570,000 | 25,039,226 | 3.40 GB | 622 MB |

### Before and after

The previous code (2262a67) could not read any `.lss` file above 64 MB: import and opening failed with "too large" for
every set from B on. So the only direct comparison is set A:

| Set A (ms, medians) | 2262a67 | DB-J |
|---|---:|---:|
| Open library entry | 232 | 150 |
| First frame after opening | 50 | 36 |
| Run History shown | 31 | 22 |
| Generated comparisons, both methods, uncached | 240 | 858 |
| One attempt: reset with upkeep | 83 | 103 |
| One attempt: save | 49 | 54 |
| Export | 342 | 331 |
| Peak RSS when opening | 61 MiB | 53 MiB |

The comparison pass is slower for library splits because history is read from the database in batches instead of
from memory. It now runs in the background and its results are cached per revision, so a frame never waits for it;
the opening and first-frame times above include no calculation. The other differences are within this machine's
variation.

### Library operations (DB-J build of 2026-12-12)

| Set | Import | Open + first frame | Run History shown / full pass | Comparisons (uncached) | Reset / save (rows) | Export | Backup |
|---|---:|---:|---:|---:|---:|---:|---:|
| A | 1.7 s | 150 + 36 ms | 22 ms / 58 ms | 0.9 s | 103 / 54 ms (22) | 0.3 s | 0.2 s |
| B | 29 s | 223 + 44 ms | 83 ms / 1.0 s | 16 s | 557 / 56 ms (54) | 2.3 s | 0.5 s |
| D1 | 36 s | 205 + 34 ms | 64 ms / 1.2 s | 23 s | 666 / 59 ms (68) | 3.2 s | 0.6 s |
| C | 149 s | 442 + 46 ms | 238 ms / 5.9 s | 101 s | 774 / 93 ms (68) | 13 s | 2.6 s |
| D5 | 173 s | 481 + 48 ms | 283 ms / 5.9 s | 126 s | 766 / 85 ms (68) | 15 s | 2.6 s |
| D10 | 390 s | 871 + 64 ms | 543 ms / 12 s | 259 s | 879 / 86 ms (68) | 29 s | 6.3 s |
| E25 | 919 s | 1,579 + 64 ms | 1.1 s / 29 s | 617 s | 890 / 95 ms (68) | 68 s | 9.7 s |

- **Opening reads no history** (0 history queries) when the comparison cache matches the revision; opening time
  grows only with the attempt list (570,000 attempts for E25).
- **A save after one attempt** writes only that attempt's rows (54–68) and takes 54–95 ms at every size, against a
  full rewrite of the `.lss` file (B: 1.1–1.3 s; C: 6.6 s; D10: 11.6 s).
- **Run History** shows its attempt list at once; the per-attempt "reached" column is filled by a background pass.
- **Comparisons** take one pass over the history per generated comparison. For library splits this runs in the
  background after a reset (the timer shows "Calculating comparisons…" and no stale values meanwhile).
- **Import** writes in one transaction, then calculates the upkeep state and the comparison cache once.
- **Backups** use SQLite's online backup. Compressing them was measured: gzip 0.50–0.57 and Brotli 0.42–0.47 of the
  original size, in about the backup's own time again. Not added (see storage-architecture.md, "Backups").

### Memory: before and after the DB-J memory fixes

The table above was measured before two memory fixes (streamed Average, Median and Balanced PB; exact-size PB chance
curves). The memory-heavy operations were measured again with the final build on B, C and D5:

| Peak RSS (MiB) | B: before | B: after | C: before | C: after | D5: before | D5: after |
|---|---:|---:|---:|---:|---:|---:|
| Import (includes the comparison cache) | 133 | 100 | 430 | 219 | 681 | 237 |
| Generated comparisons, uncached | 128 | 94 | 441 | 238 | 590 | 235 |
| Open library entry | 57 | 58 | 72 | 73 | 73 | 74 |
| Active timer: one attempt, reset with upkeep, save | 66 | 66 | 78 | 79 | 78 | 80 |
| `.lss` open (whole run in memory, for comparison) | – | 114 | – | 412 | – | 463 |
| `.lss` attempt and save (for comparison) | – | 150 | – | 617 | – | 689 |

Peak managed heap with the final build: B comparisons 26 MiB, import 32 MiB; C comparisons 199 MiB, import 149 MiB;
D5 comparisons 160–184 MiB, import 165 MiB; an open library entry 3–15 MiB; the active timer 6–26 MiB. The `.lss`
path holds the whole run: on D5, 402 MiB managed when opened and 631 MiB while saving. Comparison peaks of 2 runs on
D5: 223 and 246 MiB (before the fixes: 465–738 MiB over 3 runs).

E25 was not repeated with the DB-J final build. With the earlier build its comparison pass peaked at 2.7 GiB and its
import at 2.6 GiB. It was measured again on 2026-12-16 with the phase 1 build: see "E25 with the final build" below.

### Large `.lss` files (XML default)

`.lss` files are now read as a stream with safety limits (see storage-architecture.md, "Untrusted files") instead of
the former fixed 64 MB limit. Fixtures generated on disk and read from disk:

| Fixture | History rows | Inspect (streamed hash, peak RSS) | Open as `.lss` (peak RSS) | Import | Export | Round trip |
|---|---:|---:|---:|---:|---:|---|
| 64 MB | 481,163 | 2.1 s (58 MiB) | 2.6 s (98 MiB) | 20 s | 1.8 s | identical |
| 100 MB | 740,083 | 2.6 s (59 MiB) | 3.4 s (121 MiB) | 29 s | 2.8 s | identical |
| 300 MB | 2,221,150 | 6.6 s (68 MiB) | 9.1 s (240 MiB) | 83 s | 7.0 s | identical |
| 500 MB | 3,710,760 | 9.8 s (75 MiB) | 13.5 s (361 MiB) | 133 s | 11.1 s | identical |
| 1 GB | 7,413,460 | 18.8 s (85 MiB) | 26.5 s (655 MiB) | 264 s | 20.3 s | identical |
| 3.4 GB (E25) | 25,039,226 | 64 s (144 MiB) | 86 s (2.07 GiB) | 919 s | 68 s | – |

"Round trip": imported into a library and exported again, the text equals the original file. Streamed reading and
import use little memory at any size; opening a `.lss` file still keeps the whole run in memory (the XML default is
unchanged), about 0.6 GiB per 1 GB of file.

### Largest tested sizes

- **25,039,226 history rows** (E25: 100 segments × 570,000 attempts, a 3.4 GB `.lss` file): imported, opened,
  timed, saved, exported and backed up. This is the largest size tested, not a limit. Above some size the full
  passes (comparisons: 10 minutes for E25 with the DB-J build, 5 minutes with the 2026-12-16 build; Run History's background pass: 29 s, 15 s) and the import become impractical,
  and opening the same data as `.lss` needs about 2 GiB.
- The 64 MB limit is gone. The remaining limits protect against hostile files (element and attribute sizes, nesting,
  entity expansion, images), not against large histories.

### Equivalence and reliability

- **Comparisons:** library splits use the same generators as `.lss` splits. The streamed Average, Median and
  Balanced PB were checked against the previous implementation: 11,750 run and timing-method pairs × 8 comparisons,
  0 different. `storage-fuzz 5000` (5,000 random timer sessions against an in-memory twin, final build): 77,533 resets, each
  saved; 19,241 reopenings; 2,220,624 generated comparisons compared; 0 different; exit 0.
- **Storage soak** (`storage-soak 60`, final build): a 30 × 1,500 run grows and shrinks for an hour with random
  sessions on two timers at once (history in memory and in the library), compared after every reset. 12,396 resets,
  89,503 timer commands, 201 edits, 198,336 generated comparisons compared, 495 whole-run checks, 309 library
  reopenings (12 with a new timer), 123 verified backups, 123 exports equal to the in-memory file, 3,590 listings
  from a second connection meanwhile: **0 differences, integrity checks clean, exit 0.** Saves: median 2.2 ms, p99
  27 ms, maximum 51 ms. Other tests ran on the machine at the same time.

### Memory growth over long sessions (investigation)

The first 60-minute soak (2026-12-12, same checks, passed) showed resident memory rising from 97 to 210 MiB, about
9 KB per reset, while the history shrank. Resident memory alone does not prove a leak, so the soak now also prints
the live managed heap (after a full collection, in the test tool only) and the store's session state:

- **The growth was real and managed:** in a 10-minute run the live heap grew from 6 to 15 MiB (about 2.6 KB per
  reset). Mapped files and shared memory stayed flat; anonymous memory grew.
- **Cause: the store's session log.** It keeps the value each save replaced, so that a view taken before the save
  (an editor copy, a background calculation) keeps its own state. Nothing was ever removed from it: about 90 logged
  writes per reset in the soak, 101,552 after 3 minutes. The timer's overlay and the attempt list were counted as
  well and did not explain it. That nothing else grows (comparison caches, SQLite statements) follows from the flat
  heap after the fix, below.
- **Fix:** the store tracks its views weakly and drops logged values that no live view can need (at or below the
  oldest live view's generation, every 64 generations). A save also no longer rewrites or logs entries that are
  already stored, which happened after each reopening of the library. No collection or trimming is forced.
- **After the fix** (final 60-minute soak): the live managed heap stayed at 2–4 MiB for the whole hour, the log at
  3,354 entries at most, and resident memory between 94 and 124 MiB at the minute marks (highest sample 133 MiB) (105 MiB after 50 resets, 117 MiB at the
  end) without a steady climb.
- **What still grows with a session:** the timer's overlay of entries added since the splits were opened (about 13
  per reset here) and the store's note of what it wrote. Both are released when the splits are opened again. This is
  bounded by the session's attempts, not by the history.


## Final roadmap phase 1 (2026-12-16): analytics queries, comparison calculation, E25 again

### Generated comparisons after a reset (profiled)

`dbj-bench comparisons-profile DB` times the background calculation after a reset part by part. On 100 × 10,000
(437,143 history rows) with the DB-J build every part read the whole history from the library again: about 14 full
passes (each generated comparison in both timing methods, the Sum of Best branches, the PB chance curves), 0.3–1.1 s
each, 7.4 s in total. No single part dominated: the cost was the repeated reading, not the arithmetic.

**Change:** for one background calculation, stored histories up to 1,500,000 entries in total are read once into
read-only in-memory maps (`TimerEngine.Materialize`, about 40 bytes per entry, released when the calculation ends);
every generator then runs over the same entries in the same order with the same arithmetic. Larger histories are
streamed as before. On the same data: one read of 464 ms, then 1.1 s for everything (7.4 s before); the managed peak
of the benchmark process rose from 19 to 53 MiB during the calculation.

**Exactness:** the fuzz test now also computes, after every reset of every session, all generated comparisons (full
and simple Sum of Best), the Best Segments branches and every PB chance curve with and without the in-memory copy:
`storage-fuzz 300`: 4,507 calculations compared, 0 different. The existing equivalence checks (library against an
in-memory twin) pass unchanged.

**Not changed:** above 1.5 million entries every pass still reads the library; on E25 one pass is about 15 s and
the whole calculation 313 s (below). Incremental maintenance of the generators was not attempted: Average, Median and
Balanced PB depend on the order and arithmetic of the full history, and an incremental floating-point version would
not give bit-identical values. The display shows "Calculating comparisons…" meanwhile, never older values.

### Run Analytics from library queries

Run Analytics builds one report (`RunAnalytics.Build`) from the run's attempt list and segment records plus three
history questions: the last segment each attempt reached, each segment's single times (not after a skipped split,
not imported), and Real Time sums for undated attempts. For a library entry the questions are indexed queries on a
read-only snapshot (`LibraryDatabase.BeginAnalytics`, its own connection, so saves are neither blocked nor mixed in);
for the splits in use they are passes over a copy. The statistics themselves (mean, median, quartiles, playtime)
are computed by the same code for both, so only the selection differs, and that is tested:

- `analytics-fuzz 3000`: 3,000 random irregular runs (skipped and combined entries, imported and duplicate ids,
  undated attempts, a daylight-saving change), 23,664 reports from library queries against the memory passes,
  17,664 of them with a date range, both timing methods: 0 different. The report over the whole history also equals
  the earlier functions (RunHistory.Summary, Segments, Improvements, Days) for every run.
- A save while a report reads does not change what it reads; a new report sees the save.

| Dataset | History rows | Library queries | Earlier path (open, then passes over the views) |
|---|---:|---:|---:|
| 100 × 10,000 | 437,143 | 0.77–0.82 s (75 MiB peak RSS) | 1.79–1.91 s (82 MiB) |
| E25: 100 × 570,000 | 24,984,127 | 29.0–29.4 s (430 MiB) | 83.0 s (643 MiB) |

Real Time, whole history, Sum of Best in the simple form (the full Sum of Best adds its own pass in both paths). The
100 × 10,000 figures were taken while E25 ran in the background (load about 4), the E25 figures on an otherwise idle
machine (load about 2). Charts draw at most 600 points per series: longer series are cut into equal groups of
consecutive values, each drawn as its fastest and slowest value (nothing averaged away; the chart says when this
happens).

### E25 with the final build (2026-12-16)

Regenerated with `dbj-bench gen 100 570000` (the same generator and shape as before; this run produced 24,984,127
history rows, the earlier one 25,039,226, because the generator's random gaps differ). One run per operation, each in
its own process. Builds of the project ran at the same time during import and comparisons (load 3–7), so CPU times
carry that noise; memory figures do not depend on it.

| Operation | Final build | Earlier build (DB-J, 2026-12-12) |
|---|---|---|
| `.lss` file / library | 3.39 GB / 0.62 GB | 3.40 GB / 0.62 GB |
| Import (streamed) | 500 s, peak RSS 917 MiB | 919 s, peak 2.6 GiB |
| Open (no history read) + first frame | 939 + 35 ms, peak RSS 140 MiB | 1,579 + 64 ms |
| Reset with upkeep / incremental save | 330 / 55 ms (68 rows) | 890 / 95 ms (68 rows) |
| Run History: list shown / full attempt pass | 0.61 s / 15.4 s, peak 385 MiB | 1.1 s / 29 s |
| Generated comparisons, both methods (streamed: above the in-memory limit) | 313 s, peak RSS 746 MiB | 617 s, peak 2.7 GiB |
| Run Analytics (library queries / earlier path) | 29 s / 83 s | – |
| Export (streamed) | 42 s, peak RSS 166 MiB | 68 s |
| Opening the 3.4 GB `.lss` file directly (XML default) | 41.6 s, peak RSS 2.07 GiB | 86 s, 2.07 GiB |
| Temporary disk use | 3.8 GiB (fixture and library), removed afterwards | – |

Part by part (`comparisons-profile`, one process, managed peak 991 MiB because it keeps every result): Worst Segments
44 s (RT) and 62 s (GT), Sum of Best branches 29 s and 47 s, PB chance curves 51 s, every other generator 15–21 s.

25 million rows remain the largest size tested, not a limit; whole-history passes stay minutes long at that size.

## Final roadmap phase 5 (2026-12-16): long reliability tests

**How memory was sampled:** without forcing a collection or trimming memory, following the roadmap's rule.
"Managed" is the heap after the runtime's own most recent full collection, without free space. Resident memory is
read as the process runs. Earlier soaks in this file sampled after a forced collection, so their resident figures
are about 100 MiB lower and cannot be compared directly.

**Desktop soak, 1 hour** (`--benchmark 3660 … soak`, virtual KWin 1280×900, temporary data, build of 3d46037 plus
the sampling change):
- **Scenario:** styled layout, three connected web displays and the timer cycling all the time. Every minute the
  Layout Editor opened and one web client reconnected.
- **Totals:** 549 attempts; the history grew from 301 to 354 attempts; 60 reconnects. Result: **pass**.

| Measure | Minutes 0–5 | Minutes 18–60 | Result |
| --- | --- | --- | --- |
| Resident memory | 322–432 MiB | 482–501 MiB (512 at the last sample) | settles by minute ~18; growth middle → last third +5.3 MiB (limit 16) |
| Managed memory | 9.7–16.9 MiB | 15.5–16.5 MiB | flat (−0.1 MiB middle → last third) |
| Open files / threads | 253 / 23 | 255 / 22–23 | flat |
| Frames/s, web messages/s | | 26.4–27.2, 14.7–14.9 | steady |
| Render caches (texts / outlines / brushes) | | at most 1,458 / 728 / 19 | within 2,048 / 1,024 / 512 |
| UI delay (worst per minute) | | median 1.9 ms, worst 7.3 ms | no trend |

**Storage soak, 1 hour** (`storage-soak 60`, experimental library):
- **Totals:** 73,737 resets, 535,117 timer commands, 1,267 edits, 1,179,792 comparisons compared with the in-memory
  timer, 2,949 whole-run checks, 1,843 reopenings, 737 backups, 737 exports, 3,596 concurrent listings.
- **Results:** 0 differences, and integrity checks clean. Save median 0.9 ms, p99 7.0 ms, max 27.5 ms. Resident
  memory 97 → max 142, end 120 MiB. The managed heap after full collections stayed at 3–10 MiB, following the
  history size (18,541 → 17,542 rows). Result: **pass**.

**8-hour storage soak and 24-hour desktop soak** of the candidate build `c2e400c` (the portable package's binary;
the probe built from the sanitized source).

**Storage soak, 8 hours** (`storage-soak 480`, experimental library):
- **Totals:** 320,968 resets, 2,319,309 timer commands, 5,278 edits, 5,135,488 comparisons compared with the
  in-memory timer, 12,838 whole-run checks, 8,024 reopenings (320 with a new timer), 3,209 backups, 3,209 exports,
  28,735 concurrent listings.
- **Results:** 0 differences, and integrity checks clean. Save median 1.3 ms, p99 12.3 ms, max 59.7 ms; slowest
  background calculation 250 ms.
- **Memory:** resident 99 MiB after 50 resets → max 166, end 100 MiB. Median resident memory per third: 123, 121,
  114 MiB (no growth). The managed heap after full collections follows the history size (median 7.9, 10.2,
  10.6 MiB per third; history 18,541 → 20,862 rows, pruned back periodically).
- Result: **pass**.

**Desktop soak, 24 hours:** interrupted at about 22.8 hours, not completed. On 2026-12-17 at 13:03, about 20 seconds after a game was started on the same machine, GPU buffer allocations failed both in the soak's virtual session (`glXMakeContextCurrent failed`) and in the real desktop compositor (`DRM_IOCTL_MODE_CREATE_DUMB failed: Cannot allocate memory`), and the machine had to be restarted. The soak's per-minute samples were in a temporary folder and were lost with the restart. The last sample read (minute 480) was healthy: resident 298 MiB, managed heap 17.7 MiB, 255 open files, 23 threads, 26.4 renders/s, UI delay at most 8.4 ms per minute. Video memory was not sampled, so whether the soak contributed to the shortage cannot be told from this run. Result: **incomplete, not passed**. The owner accepted the 1-hour desktop and 8-hour storage soaks for the initial public alpha and decided not to rerun it now. CPU-only soak tooling: `tools/soak/`.
