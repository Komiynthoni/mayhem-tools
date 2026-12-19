# Mayhem Tools — Release & Changelog Rules

Whenever making a code or UI change in this repository:

1. **Keep Windows & macOS in parity:** Apply shared UI, feature, and version changes to both `MayhemTranslatorDesktop` (Windows WPF) and `MayhemTranslatorMac` (Apple Silicon Avalonia), plus `packaging/Info.plist`.
2. **Bump the version:** Increment the version consistently across both `.csproj` files, `packaging/Info.plist`, `MainWindow.xaml` / `MainWindow.xaml.cs`, and `MainWindow.axaml` / `MainWindow.axaml.cs`.
3. **Write a human changelog entry:** Add a new section at the top of `CHANGELOG.md` and in both in-app **Changelog** tabs using short, plain bullet points (no marketing buzzwords, emoji bullets, or AI-sounding filler).
4. **Verify both builds:** Run `dotnet build MayhemTranslatorDesktop.sln -c Release` and `dotnet build MayhemTranslatorMac.sln -c Release` and confirm 0 errors before committing.
5. **Always publish a unified Latest release:** Commit and push `main`, then create and push the matching `v<major>.<minor>` git tag (e.g. `v1.5`) so `.github/workflows/release.yml` automatically builds and publishes both `MayhemTranslator.exe` and `MayhemTranslator-macOS-arm64.zip` as the **Latest** GitHub Release.
