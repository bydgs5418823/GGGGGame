# D 首轮玩家操作测试场

在 `who-sent-this-guy/` 下执行。使用 Godot 4.7.2 **.NET 版**和 .NET 8 SDK。下文的 `godot` 指向该版本的可执行文件。

```sh
dotnet build Who_sent_this_guy.csproj
godot --headless --editor --import --rendering-method gl_compatibility
godot res://tests/player_operations/player_operations_test.tscn
```

也可在 Godot 编辑器打开该场景并按 F6。场景启动后默认选择普通模拟服务。WASD 移动，按住 Shift 冲刺，空格跳跃，鼠标左右移动可转向，上下移动可抬头、低头，两种视角都支持直接环顾。Esc 或切出窗口会释放鼠标，单击游戏画面即可恢复。

## 鼠标灵敏度与流畅画面

按 **Esc** 打开「视角设置」。拖动滑块可以在 **0.25×～2.50×** 之间调节，第一人称和第三人称同步生效。「默认灵敏度」恢复 1.00×。点「返回游戏」或再按 Esc 即可继续。两项偏好会自动写入本机的 `user://player_view.cfg`，下次启动自动载入。

「流畅画面」将 3D 渲染宽高各降至原来的 60%，让远景使用较少的网格细节，并关闭太阳实时阴影和天空镜面反射。HUD、准星和设置面板按窗口分辨率显示。首次在 llvmpipe 等软件渲染器上启动时会自动开启，玩家可以手动切换。

此前在 Godot Compatibility / llvmpipe、1040×650 窗口下，以同一转头轨迹测量。每种模式预热 25 帧后采集 90 帧。标准模式帧时间中位数为 168.8 ms，第 95 百分位为 197.1 ms；流畅模式分别为 49.0 ms 和 65.3 ms。测量覆盖引擎绘帧，远程视频传输延迟另计。[实测记录](evidence/view-settings.log)

## 人物与场景

人物、货物、枪和配送站资产均为独立场测试用，正式美术由 B/A 确认。配送员沿用 [尺寸验证场景](../../greybox/scale_validation.tscn) 的 `PersonD` 比例。帽檐、发际线和肩袖构成角色轮廓，手套、袖口、工靴和后背邮包随对应部位移动。下图是同一角色在 Godot 内的正面、抓持侧面、背面和装备凝胶枪时的外观。

![配送员模型与手势](evidence/courier-poses.jpg)

空手走动时双臂摆动。用 **E** 抓住货物后，两臂会随确认的抓持状态向前抬起。按 **V** 可以从背后观察，再按一次返回第一人称。松手后按 **Q** 装备凝胶枪，两种视角分别显示镜头工具和右手工具。按 **1** 重置，双手恢复空手姿势。

### 移动与跳跃

按 **V** 从背后观察角色，再用 **WASD** 侧移、倒走或换向。起步和松键会经历加速和制动，步幅与身体倾斜随实际移动方向变化。按住 **Shift** 可冲刺。按一下 **空格** 起跳，腾空时保留水平惯性，仍可小幅调整方向。角色落地时屈腿缓冲，头顶有障碍时由角色碰撞体截停上升。

普通场的笼体按 10 kg 试装，离笼鸡按 2 kg 试装。抓住轻货后仍可低跳。按 **4** 切到 60 kg 重笼，用 **E** 抓住，再按 **空格**，等本人抓持解除后起跳。P2 继续抓笼，P3 继续抓鸡。35 kg 分界和轻货起跳速度 2.8 m/s 是本测试场的调试值。静态货物占位，抓放只验证请求与反馈。模拟服务直接移动占位体，松手后的重力、惯性、碰撞和双人受力待 E 联调。

[移动与跳跃实机录像](evidence/movement.mp4) · [物理帧回归记录](evidence/movement.log)

![港湾配送站实机画面](evidence/courier-yard.jpg)

## P1 复验操作

1 人实际操作，画面中的 P2、P3 为两个模拟参与者。按 **1 / 2 / 3 / 4** 重建普通、满枪、抢收或重货场景，每次从空手和新回合开始。

| 操作 | 在独立场应看到的结果 |
|---|---|
| 空手瞄准笼体裸露处按 E，移动，再按 E | 笼体 101 显示 P2、P1。松手后只剩 P2。瞄准离笼鸡再按 E，P1 与 P3 显示在实体 102 下。 |
| 按 1、Q，对准笼体按 F 或点击左键 | 枪库存从 2/3 变为 1/3，确认显示「已发射」。新增胶块与挂接，原橙色胶块保留。人物侧移时笼体停在原位。 |
| 改瞄另一处裸露表面再发射两次 | 第二发成功，库存到 0/3；下一发显示 GelGunEmpty，胶块数和抓持者保持。 |
| 按 E、切枪或抓持后松手 | 各胶块继续存在。持货时先 E 松手才能切枪。 |
| 持枪瞄准某块胶按 R | 只有指定 GelId 和它的连接消失，回收者的库存增加 1。新发射使用当前枪颜色。 |
| 按 2、Q，瞄准橙色胶块按 R | 显示 GelGunFull，3/3、目标和连接保留。满枪时回收本枪发射的胶块结果相同。 |
| 按 3、Q，瞄准橙色胶块按 R | 模拟队友抢先回收，显示 GelAlreadyRecovered，目标和该挂接消失，本枪仍为 2/3。 |

HUD 展示已确认的储量/容量、枪颜色、准星命中实体以及有效连接数。枪的储量来自整份状态快照。相应版本到达前，先到的成功结果保持等待；迟到结果和重传不会再加减库存。新回合清理旧确认。

## 模拟服务与范围

- `PlayerLab.BindServices` 接收 `IPhysicsObjectService`、`IGelService`、请求键工厂和本地玩家 ID。默认重置使用 `MockServices`。凝胶专项用同一入口装入独立测试替身，分别投递结果与快照，核对 HUD 和完整命令轨迹。
- 枪的试装容量为 3、普通储量为 2、满枪为 3，均为 Mock 参数。试装射程为 5 米，普通抓持目标距离为 1.6 米。本场仅在命中裸露笼体或离笼鸡时模拟附着；玩家发射请求保留实际命中 ID 与局部点，空处使用空提示。镜头和 HUD 也可消费世界姿态明确、无连接或多连接的独立胶块。
- 真实刚体下落、力矩、车厢固定、真实库存权威、并发抢收、正式座位与联网待联调。取消回收的双确认链路按后续派工验证。正式容量、键位、目标表面及美术由 B 协调确认。

## 独立复跑

在工程目录完成页首的构建和导入后执行。后两项使用图形显示器，鼠标与键盘通过 Godot 窗口输入。

```sh
godot --headless res://tests/player_operations/player_operations_test.tscn -- --verify
godot --headless res://tests/player_operations/player_operations_test.tscn -- --verify-movement
godot --headless res://tests/player_operations/player_operations_test.tscn -- --verify-gel
godot --rendering-method gl_compatibility --script res://tests/player_operations/mouse_look_test.gd
godot --rendering-method gl_compatibility --fixed-fps 30 --script res://tests/player_operations/gel_input_test.gd
```

## 本轮回交

| 项目 | 实测记录 |
|---|---|
| 任务 | D 的 P0/P1，覆盖 D01、D03、D04、D05、D11 及既有 D10 手势与工具挂点 |
| 开发分支 | `d/player-p0-p1`，原 PR #5 |
| 原始基线 / 整改前 Head | `151bd700bc4c095db73ab5a7adc154fe5120ac1f` / `e50b33fd3b72b206a7c8c073d8f3b844de4e09c3`。与 E 的共同起点待 B 确认。 |
| 上游规范 | `54bd31292b2e466d55a19f0a32fe7be3dd578a90`，灰盒 v0.5、API v0.6。共享契约目录的 Git 树与该上游提交一致。 |
| 实测代码 | `1a5bfd26b54d07e1d1dc88f921d4da0d504d39bf`，独立检出，Godot 4.7.2 .NET、.NET SDK 8.0.428 |
| 验收 | 本地 Mock 及可替换接口测试。E 互审、B 实机验收待办。 |

[构建和运行批次](evidence/run.md) · [玩家场回归](evidence/p1.log) · [凝胶与服务替换](evidence/gel.log) · [图形输入](evidence/input.log) · [鼠标镜头](evidence/mouse-look.log) · [本轮 HUD 录像](evidence/p1.mp4)
