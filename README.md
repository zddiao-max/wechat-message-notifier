# WeChat Message Notifier V4.0.0

> **License change (2026-12-23): ZDDIAO-MAX Restricted Use License 1.0 — No Anthropic / Claude.**
> Free use and commercial use remain available subject to the new license, except for the restricted entities and systems defined in [LICENSE](LICENSE). See [AI_POLICY.md](AI_POLICY.md).
> 本项目自本次变更起，对所有者有权重新许可的材料采用自定义源码公开许可（非标准开源许可证）。此前合法取得的 MIT 授权与第三方许可不受影响。

适用于 Windows 微信 4.x 的本地消息提醒器。V4.0.0 源码提交，未另行发布安装包或 GitHub Release。

## V4.0 主要变化

- 将界面读取隔离到独立的本地子进程，支持故障退出、读取超时和恢复。
- 保留 V3 的 WinUI 设置、托盘、Windows 系统通知、过滤规则和启动器。
- 加强可用性诊断和通知判断；读取持续中断约 25 秒时尝试提示。
- 仅使用当前用户微信界面提供的可访问内容，处理在本机完成，不接入 AI API。

将微信留在消息列表并最小化到任务栏。完全隐藏至托盘后，微信可能停止提供会话项。无法保证每条来信均可见或准确区分方向；相同摘要、快速连续来信及当前会话没有未读数时尤其如此。

## 构建与测试

在具备 .NET 8 SDK、Windows SDK 及所需 Windows App SDK 环境的 Windows 上执行 build.ps1 和 test.ps1。仓库的 NuGet.Config 指向官方 NuGet 源以供干净环境还原依赖；程序日常运行无需网络。源码提交不包含本机用户设置、日志、缓存或测试结果。

原 V3 使用说明见 [V3-reference.md](V3-reference.md)，历史版本见 Git 提交记录。既往本机测试覆盖可见窗口、最小化、读取进程退出及超时恢复；长期运行和重启后自启未充分验证。

技术参考：flyl1u/fly-island、EthanAIDev/wechat-toast、CueBeiXing/wechat-notify 的公开说明或实现。第三方组件的独立许可不因本仓库声明而改变。
