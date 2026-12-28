# DesktopWidgets Workspace Rules

## 1. GitHub 提交与发布前敏感信息必检准则（强制）

**每次向 GitHub 执行 `git commit`、`git push`、`gh release create/upload` 或创建 PR 前，必须先执行一次敏感信息全面检查，确认零泄露后再操作：**

1. **逐项扫描待提交文件与变更内容**（`git status`、`git diff --cached` 及新增文件）：
   - **禁止**包含任何真实个人邮箱（QQ / Gmail / iCloud 等）、手机号、QQ 号、账号密码、Apple App 专用密码、API Key、OAuth / GitHub Token、私钥或加密凭据；
   - **禁止**包含真实私密日历/订阅链接（如带随机 Token 或真实个人路径的 `webcal://` / `.ics` / `pXX-caldav` 链接）；
   - **禁止**包含本机用户名或绝对本地路径（如 `C:\Users\<username>\...`）、个人定位/真实公网 IP，以及运行期本地文件（`config.json`、`calendar-cache.json`、`logs/app.log` 等）。
2. **测试与文档脱敏规范**：
   - 单元测试、设计文档与示例代码中的账号、密码和链接必须统一使用无害占位值（如 `user@example.com`、`cn-user@example.com`、`abcd-efgh-ijkl-mnop`、`https://example.com/...`），严禁将排查问题时接触到的真实账号、密码或真实日志原样写进代码库。
3. **发布包复核**：
   - 生成 Release 压缩包前确认包内仅含干净的编译产物与公开文档（如 `README.md`、`LICENSE`），不含任何本地 `config.json`、缓存或日志目录。
4. **发现泄露立即阻断**：
   - 检查命中任何敏感信息时，必须先彻底清理并复检通过后才允许提交/推送；若不慎已推送，立即向用户如实报告并在用户确认后重写提交历史抹除。

## 2. 项目工程规范参考

- 架构边界（`Core` 零 WPF/Win32/NuGet 依赖、免 UAC、零警告零错误编译与全量单元测试门槛）遵循根目录 `PROJECT_GUIDE.md`。
