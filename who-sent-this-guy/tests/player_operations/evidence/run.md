# D 组 P1 整改复验

实测代码 `1a5bfd26b54d07e1d1dc88f921d4da0d504d39bf`，分支 `d/player-p0-p1`。使用独立 Git 副本，工作目录为 `who-sent-this-guy/`。上游规范 `54bd31292b2e466d55a19f0a32fe7be3dd578a90` 已合入，共享契约目录与该提交的 Git 树均为 `79d4253e7e99b23cddbfa5a758d08d9c2458dd0d`。

Linux，Godot `4.7.2.stable.mono.official.ed1daf0bf`，.NET SDK `8.0.428`。图形检查在 X11 虚拟显示器上使用 Compatibility 渲染器。实机为本地单进程，1 名本机玩家，2 名脚本参与者。当前阶段验证玩家输入、服务请求与确认反馈。

以下命令中 `SCENE=res://tests/player_operations/player_operations_test.tscn`，`TESTS=res://tests/player_operations`。`godot` 指该 .NET 版引擎。录像从同一场景的图形回归生成，已转为 H.264。

| 命令 | 退出码 | 实际结果 |
|---|---:|---|
| `dotnet build Who_sent_this_guy.csproj` | 0 | 0 警告，0 错误。[日志](build.log) |
| `godot --headless --editor --import --rendering-method gl_compatibility` | 0 | 独立检出的 GLB、场景及脚本完成导入。 |
| `godot --headless "$SCENE" -- --verify` | 0 | P1 PASS。抓放分组、手势、两种相机挂点、发射、回收及拒绝均通过。[日志](p1.log) |
| `godot --headless "$SCENE" -- --verify-movement` | 0 | MOVEMENT PASS。移动、限速、轻重跳、本人释放、落地缓冲和低顶通过。[日志](movement.log) |
| `godot --headless "$SCENE" -- --verify-gel` | 0 | GEL P1 PASS。空枪、满枪（本枪及外来胶块）、抢收、重传、服务替换及版本回放通过。[逐项日志](gel.log) |
| `godot --display-driver x11 --rendering-method gl_compatibility --script "$TESTS/mouse_look_test.gd"` | 0 | MOUSE LOOK PASS。灵敏度、两种镜头、俯仰限制、失焦与恢复通过。[日志](mouse-look.log) |
| `godot --display-driver x11 --rendering-method gl_compatibility --fixed-fps 30 --script "$TESTS/gel_input_test.gd"` | 0 | GEL INPUT PASS。鼠标点击发射后库存 1/3、连接 2 条。操作 E、Q、V 并侧移 3.12 米，笼体位移 0.000 米。[日志](input.log) |
| `godot --display-driver x11 --rendering-method gl_compatibility --resolution 1040x650 --fixed-fps 30 --write-movie ../../hud.avi "$SCENE" -- --verify` | 0 | 图形窗口加载整场，P1 PASS，录像含发射、回收与两个拒绝场景。[录像](p1.mp4) · [发射后的 HUD](courier-yard.jpg) |

替身使用本机玩家 9、枪 91、胶块 77，与默认夹具的标识不同。先投递结果、再投递世界快照，以及反向投递、重复、旧回合均已复跑。库存保持最新绝对值 4/7，双方端点顺序、多个连接及独立无连接胶块均可显示。调用轨迹依次为 Fire、Grab、MoveGrip、Release、Recover（拒绝）、Recover（接受）。同键重传在独立 Mock 用例中按原结果返回，恢复一次库存。

复跑中曾发现测试夹具误增场景回合，令替身抓取被正确拒绝。修正测试回合后，从独立检出重新运行上表全部命令。

真实刚体、力矩、车厢物理约束、真实服务的权威库存、并发和正式联机均待 E 联调。B 实机验收待办。当前仓库没有 GitHub Actions 工作流。
