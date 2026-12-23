# ChronoTap（时序轻点）· Windows 桌面操作录制、重放与定时调度工具

基于 **.NET 9 + WPF + 原生 Win32 Hook / SendInput** 实现的 Windows 桌面键鼠自动化软件，支持高 DPI 多屏精准录制、可视化步骤编辑、多参数安全重放、多策略定时调度及系统托盘后台驻留。

## 核心功能
- **全局键鼠录制**：独立高优先级 STA 消息泵线程承载 `WH_MOUSE_LL / WH_KEYBOARD_LL`，支持左右中键、侧键、纵横向滚轮及系统组合键（`Alt+Tab` 等）；自动过滤模拟事件、控制热键及点击本程序停止按钮产生的末尾自点击。
- **双模式轨迹采样与压缩**：支持“完整移动轨迹（节流采样）”与“仅关键点击/按键”两种录制模式，编辑器内支持一键压缩冗余轨迹且严格保持总耗时守恒。
- **JSON 脚本库与可视化步骤编辑**：可读 UTF-8 JSON 原子持久化存储，支持新建、导入/导出、复制、重命名、撤销/重做（`Ctrl+Z / Ctrl+Y`）、快捷复合插入（单击/双击/组合键/Unicode 文本/纯等待）、十字准星屏幕坐标拾取、批量缩放延迟及按键成对校验。
- **高精可控重放与安全防失控**：支持 `0.5x ~ 5.0x` 倍速、指定次数/无限循环、随机延迟与坐标微抖动、绝对像素/跨分辨率比例缩放；支持急停自动释放全部未抬起键鼠防卡死、鼠标甩至屏幕左上角 `(0, 0)` Fail-Safe 急停、UIPI 权限拦截检测与一键管理员提权重启。
- **多策略定时重放与托盘后台驻留**：支持单次指定时间、持久化倒计时、每日、每周指定星期、固定间隔（含生效时间窗与最大次数）5 类触发器，具备休眠错峰策略（`MisfirePolicy`）、锁屏检测、防休眠、定时冲突仲裁（排队/跳过/抢占）与单实例互斥保护。

## 默认全局热键（可在“系统设置”中自定义）
- `F9`：开始 / 停止录制
- `F10`：开始 / 暂停 / 继续重放
- `F8`：全局紧急停止（运行期间同时支持底层钩子 `F12` 急停，并可选开启 `Esc` 及左上角急停）

## 构建、测试与单文件发布

```powershell
# 运行全部单元测试与协调器集成测试
dotnet test ChronoTap.sln -c Release

# 编译 Release 版本
dotnet build ChronoTap.sln -c Release

# 发布轻量单文件 exe（需目标机器安装 .NET 9 Desktop Runtime）
dotnet publish src/ChronoTap.App/ChronoTap.App.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish/framework-dependent

# 发布零依赖自包含单文件绿色 exe（开箱即用）
dotnet publish src/ChronoTap.App/ChronoTap.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish/self-contained
```

## GitHub Actions CI / Release

- **CI（`.github/workflows/ci.yml`）**：向 `main` / `master` / `develop` 推送或提交 PR 时自动执行 `Release` 零警告编译、全部单元测试与 `win-x64` 单文件试打包，并上传测试报告与预览构建产物。
- **Release（`.github/workflows/release.yml`）**：推送 `v*` 版本标签（例如 `git tag v1.0.0 && git push origin v1.0.0`）或在 Actions 页面手动触发 `workflow_dispatch` 时，自动通过测试校验并发布自包含绿色版、轻量框架依赖版两个压缩包及 `SHA256SUMS.txt` 到 GitHub Releases。
