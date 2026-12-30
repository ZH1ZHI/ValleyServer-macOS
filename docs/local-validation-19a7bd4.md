# Local verification of build 19a7bd4

Run on 2026-12-29 and 2026-12-30 on Apple Silicon with the extracted CLI from #28 and the local 1.6.15.24356 game assemblies. The test clients are headless and use loopback UDP. These measurements predate the later gameplay branches. They do not cover a second device, FRP, GUI play or an unattended day of real time.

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

## Ordinary new farm through the Crafts Room

Two local readers started in spring on day 1. The normal journey completed 365 nights and all four seasonal bundles. The host assembly SHA-256 prefixes were `f50c9e6e21ba` for LAN and `cde56ce52b87` for Standalone throughout. All 46 compressed shutdown snapshots were re-read. Their raw hashes, decoded state digests, world identity and revisions matched the journey ledger. The last snapshot also passed the continuation and Crafts Room checks.

| Stage | Day | Revision | Shared gold |
| --- | ---: | ---: | ---: |
| First spring stop | 1 | 220 | 0 |
| Bus repaired | 236 | 43117 | 1285 |
| Two fares and return, after rejoin | 236 | 43218 | 285 |
| Crops rechecked | 341 | 50390 | 179 |
| Second desert visit and donations | 346 | 52150 | 154 |
| Crafts Room rechecked | 366 | 57069 | 154 |

The day 366 save contains 902 item flows and two restored rooms. Preserve the whole evidence directory including the ledger, shutdown images and live test farm. Continue from a separate copy with the same host and client assemblies.

```sh
python3 tests/ValleyServer.Lan.GameTests/run.py --server "$HOST_EXECUTABLE" \
  --forage-journey island --continue-journey "$EVIDENCE_COPY"
```

Do not splice the archived runs into the new farm's ledger. A complete island audit requires the final ferry confirmation on the same farm.

## Mine donations and shared earnings on the same farm

The two clients continued from day 366. They collected and donated six minerals, then shipped seasonal forage until their shared wallet reached 105,092g on day 757. A reverse-order restart preserved 2,419 item flows and 49 donations across two restored rooms at revision 159967.

A network change interrupted one shipment run after the clean stop on day 449. We kept that incomplete run separately. The next run used a fresh directory with the original shutdown bytes from the last two verified stops. The partial segment contributed no nights or sales to the totals.

The offline audit verified all 64 completed stops, including the original hashes, the same farm and assembly fingerprints, and all 756 nights in both logs. The audit checked 15 purchases, 90 shipping deposits and eight travel responses.

### Recovering an interrupted test

Stop the journey first. If a partial stage changed the farm and the usual continuation refuses it, leave the source untouched. Use the following commands from the checkout that contains the evidence. Set `EVIDENCE` to the original test directory under `dist/lan-game-tests` and use the same published executable.

```sh
COPY=$(python3 tests/ValleyServer.Lan.GameTests/recover_journey.py "$EVIDENCE") &&
python3 tests/ValleyServer.Lan.GameTests/run.py --server "$HOST_EXECUTABLE" \
  --forage-journey island --continue-journey "$COPY"
```

Recovery requires a complete ledger and at least two compressed, checksummed shutdowns. It replays the recorded stages and builds a separate test farm from the original bytes of the last two verified stops. Incomplete play since that point stays in the original directory. A changed digest, missing archive, unsafe path or invalid stop aborts the copy. Never use this helper on a player's live farm.

A second recovery of the day 449 stop left all 180 source files byte-identical. Two headless clients continued that copy through day 477. All 53 stops passed the offline replay including menu answers. The 28-night segment matched the main run's 30,500g balance, 1,346 item flows, donations and rooms. It adds no nights to the main run.


## Community Center on the same farm

After the wheat and hay purchases, both players completed their remaining donations through regular play. Day 1191 reached all 110 slots and all six rooms. After restarting in reverse order, the invitation was present, no repair materials had been granted and the ferry was still closed.

| Day | Verified stop | Filled slots | Restored rooms | Wallet |
| ---: | --- | ---: | ---: | ---: |
| 901 | First market run | 78 | 2 | 105,183g |
| 957 | Second market run | 91 | 2 | 93,038g |
| 1013 | Third market run | 101 | 2 | 83,713g |
| 1069 | Fourth market run | 105 | 4 | 80,628g |
| 1125 | Fifth market run | 108 | 5 | 79,228g |
| 1181 | Sixth market run | 109 | 5 | 78,628g |
| 1191 | All rooms after restart | 110 | 6 | 78,068g |

Through revision 207357 the audit covered 78 stops, 1,190 nights, 2,882 item flows, 78 checkouts, 101 shipping deposits and 97 donation menu interactions. These totals include the earlier stops.

## Dock repairs and the first two trips to Ginger Island

同一新档从第 1 天跑到第 1745 天。两名测试角色通过正常交易和采集备齐修船材料，交付当日渡轮仍关闭。次日每人付 1,000g 登岛，免费返回。逆序重连后，余额、修复状态和两人的返回位置保持一致。以上均为本机无窗口测试。

The two clients collected 200 hardwood in the Woods and bought five iridium bars and five battery packs from the Forest trader. Their purchases after the Community Center cost 33,500g. The server debited the three stacks exactly once at the ticket machine, hull and anchor. The boat remained closed that day and opened after one overnight settlement.

| Stop | Day | Game time | Revision | Wallet |
| --- | ---: | ---: | ---: | ---: |
| Parts confirmed after restart | 1744 | 06:00 | 251163 | 44,568g |
| All three repairs paid | 1744 | 09:00 | 251361 | 44,568g |
| Ferry available | 1745 | 06:00 | 251542 | 44,568g |
| Two fares, island arrival and free returns | 1745 | 09:00 | 251743 | 42,568g |
| Reverse-order reconnect | 1745 | 09:00 | 251747 | 42,568g |

Both passengers reached `IslandSouth` and returned to `BoatTunnel`. Reconnecting changed only the revision. Across the entire run, 177,428g in income paid for 88,360g in purchases, 42,500g in Vault contributions, 2,000g for bus tickets and 2,000g for the ferry. The remaining 42,568g matched the shared wallet.

The final audit checked 103 stops, 1,744 nights and 2,991 item flows on one farm and one host build. It matched 97 note menus, 84 checkouts, 101 shipping deposits and all 15 travel and repair prompts with their responses. The material report traces 106 bundle contributions and three dock deliveries. Four Vault payments account for the rest of the 110 Community Center slots.

To recheck a completed local evidence directory, run the following from the repository root. Neither command opens the game or starts a server.

```sh
python3 tests/ValleyServer.Lan.GameTests/audit_journey.py "$EVIDENCE" --require-answers
python3 tests/ValleyServer.Lan.GameTests/audit_journey.py "$EVIDENCE" --require-answers --materials > materials.csv
```

The day counts describe this seed and test route. The audit does not cover graphics, live human input or cross-machine play.
