# Local coop and multiplayer checks, 2026-12-30

这次在同一台 Apple Silicon Mac 上验证了投蛋、计时、出壳、命名和重连。八人测试使用八个本地协议连接和模拟弱网。原版客户端图形交互、真人联机、Mac mini 和 FRP 仍待验证。公开下载包没有变化。

The development package used the host at `29aaa12` (#34), the manager from #33 and the local test tools from #30. The test driver used installed 1.6.15.24356 game assemblies without opening a game window. Both the CLI and the manager's embedded host ran independently of those assemblies.

## Incubator checks

- The native drop-in action caused a predicted backpack update before the server received the input. The test checked that an out-of-range duck egg was restored and a valid gold-quality chicken egg was debited exactly once.
- Both peers observed the same incubator. The countdown decreased during play, read 7,560 minutes on the first morning and reached zero on the seventh. The egg stayed in place until entry.
- A visitor triggered the hatch. The owner named the chick once. A reverse-order rejoin found one named chick and an empty incubator. Separate engine tests covered a full coop, a failed save and year rollover.
- The two targeted scenarios and their four follow-ups passed with 111 dropped, 147 duplicated and 191 delayed datagrams in the loopback simulator.

To repeat the local network checks from the repository root, set `CLI` to the extracted CLI directory. Running the test driver requires the game and development tools on the test machine.

```sh
T=tests/ValleyServer.Lan.GameTests
python3 "$T/run.py" --server "$CLI/app/ValleyServer.Lan" --impaired \
  --network-case incubation --network-case incubator-input
python3 "$T/run.py" --server "$CLI/app/ValleyServer.Lan" --network
python3 "$T/local_capacity.py" --server "$CLI/start.sh" --players 8 --days 112 --impaired
```

## Regression coverage

| Suite | Result |
| --- | --- |
| Standalone engine | 350 passed |
| LAN | 291 passed |
| Python tools on the combined source tree | 83 passed |
| Swift with an explicit packaged host | 48 passed, zero skipped |
| Local game networking | 86 cases and 32 follow-ups passed, including the coop checks |

The eight-player run included competing claims on the eighth slot, rejection at capacity and replacement after a disconnect. All 56 directed peer views and eight occupied beds were checked. The server completed 112 consecutive overnight synchronizations. On day 113 the players rejoined in reverse order and the revision advanced from 2055 to 2075. The simulator recorded 5,837 drops, 7,618 duplicates and 10,285 delays across play and rejoin. In a separate run, the same host released eight abruptly lost connections after 25.1 seconds and accepted the returning players.

During the first 558.78 seconds of the 112-night test the host process used 14.572 seconds of user CPU and 7.962 seconds of kernel CPU, averaging 4.03% of one core. Peak resident memory was 134.69 MiB. This short scripted run excludes the clients and network simulator. It cannot predict peak load during real play.

## Upgrade and packaging

- A fresh day-2 farm with 195g reached day 4 with 585g on both the candidate and the previous host using separate copies. The explicit previous-generation recovery test preserved the source bytes.
- The longer [fresh-farm run](https://github.com/ZH1ZHI/ValleyServer-macOS/blob/8f55591f01aedc3729db14c1d98929e4807dfab6/docs/local-validation-19a7bd4.md) ran on `19a7bd4`. Two separate copies of its verified shutdowns were reopened first in the new CLI, then in the manager's embedded host. The only changed field was the revision. Day 1191 retained 2,882 item flows and 78,068g. Day 1745 retained 2,991 flows, 42,568g, both passengers and both return positions.
- A second build used an empty package cache. All 206 ZIP entries matched the first build in path, contents and permissions. The compressed archives had different checksums. Both passed their own checksum validation. The extracted launcher worked under a path containing spaces and Chinese characters with no SDK on the launch path. The history test completed 22 graceful restarts.
- The CLI and manager passed the dependency check on 14 ARM64 images. The manager was signed locally with an ad hoc identity. The tests did not establish notarization or Gatekeeper acceptance.
