# PCL for CAUMC

CAUMC 社区维护的启动器，基于龙腾猫跃的 [PCL](https://github.com/Meloong-Git/PCL)。

[下载最新版](https://github.com/apshiap05/community-PCL-for-CAUMC/releases/latest) · [服务器列表](https://doc.caumc.cn/?post=8) · [CAU 皮肤站](https://skin.caumc.cn/)

## 开始游玩

Windows 10 / 11 需安装 .NET Framework 4.8。把 EXE 放进游戏文件夹，双击打开。

1. 在左侧登录。主服务器需要 CAU 账号，注册和创建角色可看「皮肤站指南」。
2. 在「服务器列表」选择「进入服务器」。缺少游戏时，确认「安装并进入」即可。
3. 想用已有版本，展开「查看详情」手动选择。各服单独记住选择，左侧「启动游戏」的默认版本保持不变。

## 管理游戏

- 初次使用可导入旧 PCL，之后入口在「版本选择」左下方。也可以直接拖入整合包。
- 进过的服有新包时会提醒。新包独立安装，旧版和存档保留。完整校验后可只补缺失的文件。
- 下载进度、失败重试和中断恢复都在「任务」里。默认分配 6 GB 内存，已有设置沿用。

## 构建

需要 .NET 10 SDK、Visual Studio .NET 桌面构建工具和 .NET Framework 4.8 目标包。

```powershell
git clone --recurse-submodules https://github.com/apshiap05/community-PCL-for-CAUMC.git
cd community-PCL-for-CAUMC
./build.ps1 -RunTests
```

程序生成在 `dist/PCL-for-CAUMC-版本号.exe`。构建时可用环境变量 `PCL_BUILD_MS_CLIENT_ID` 和 `PCL_BUILD_CF_API_KEY` 注入登录与下载配置。

官网和 GitHub Releases 均使用上述文件名。启动器选择最高正式版，同版优先官网。

基于 PCL `6b9a50d`（2.99.0.0）。许可见 [LICENCE](LICENCE)，组件署名见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。[支持原作者龙腾猫跃](https://meloong.com/afd/a/LTCat)。
