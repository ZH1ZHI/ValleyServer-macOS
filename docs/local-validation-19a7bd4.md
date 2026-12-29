# Local verification of build 19a7bd4

Run on 2026-12-29 on Apple Silicon with the extracted CLI from #28 and the local 1.6.15.24356 game assemblies. The test clients are headless and use loopback UDP. These measurements predate the later gameplay branches. They do not cover a second device, FRP, GUI play or an unattended day of real time.

## Eight slots and 112 nights

Run from the repository with SERVER pointing to the extracted start.sh and the matching game installed.

```sh
python3 tests/ValleyServer.Lan.GameTests/local_capacity.py \
  --server "$SERVER" --players 8 --days 112 --pace-seconds 10
```

Two claims on slot 8 produced one winner. The host rejected an additional connection at capacity, released a slot and accepted a replacement. All eight beds and 56 directed peer views agreed through 112 synchronized mornings. After shutdown, the same eight players joined in reverse order on day 113. Revisions advanced from 2163 to 2179.

| Server process only, first run | Value |
| --- | ---: |
| Wall time | 1,206.66 s |
| User + kernel CPU | 26.830 + 22.207 s |
| Average share of one core | 4.06% |
| Peak RSS over process lifetime | 127.88 MiB |
| Five-second samples with all eight online | 239 |
| Peak RSS of those samples | 120.41 MiB |
| Median RSS in the first and last thirds | 104.17 / 97.92 MiB |

The sampled peak can miss brief allocations. The lower ending median does not rule out slow leaks. This run paced sleeps and reconnects. Do not extrapolate these values to eight people continuously exploring different maps.

## Archived farm checkpoints

Two separate copies of the same historical test world were used. Each source snapshot was identified by the shutdown revision and save ID, matched against the journey digest, and checked against the corresponding history prefix. Only the snapshot bytes and the matching prefix went into each scratch farm with a new manifest. The original history stayed untouched. No resources, progress flags or payments were injected.

| Copied checkpoint | Start | After continuing on this build |
| --- | --- | --- |
| `market-1293` | Day 1349, revision 212124 | Day 1401, revision 214631. All six rooms restored and invitation present after restart. |
| `parts-confirm` | Day 2498, revision 280848 | Day 2499, revision 281432. Dock repaired, ferry available the next morning, first paid trips, free returns and a final restart with 51,213g. |

These are two recovery tests. The intervening days were not replayed on this build and neither run extends the fresh farm below.
