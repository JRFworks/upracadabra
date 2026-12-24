# Upracadabra!

*Because “Appracadabra” was taken.*

Check for Windows app updates in one place. Upracadabra compares installed versions with WinGet, Microsoft Store and supported publishers. You choose what to install.

**Windows x64 · [MIT license](LICENSE.txt) · [Code signing policy](#code-signing-policy)**

The source is available now. There’s no official installer yet. You can [build the app](#build-from-source) or [report a problem](https://github.com/JRFworks/upracadabra/issues/new?template=bug_report.md).

## Check for updates

Select **Check now**. The **Updates** tab lists available updates and flags apps that need a manual check. The heading counts confirmed updates and checks separately. Select a row to see its versions and the next step in **App details**. When the pane is hidden, press **Enter** on the row or use the details icon beside **Application**. Websites open only when you choose a link.

**All apps** starts with a shorter list. Turn on **Show components and unchecked apps** at the bottom right to include shared runtimes, device software and apps without a version comparison. The tab count changes with the switch. Every scan still covers the full inventory, and updates stay visible. **No update available** means the scan has no newer release to offer for that entry. Open **App details** to see what the source could confirm.

When a startup scan finds no updates or manual checks, Upracadabra opens **All apps** and shows a brief summary. **Check now** leaves your current tab selected. Expand **Scan coverage** in **Scan details** for the full inventory, version results and remaining items. The copy icon includes both coverage and timing even when collapsed.

Choose a column heading to sort. The arrow shows the direction within each group. Select the same heading again to reverse it. **Available** keeps versions together in both directions, followed by Store confirmations without a version and then empty cells.

Press **Ctrl+K** or **Ctrl+F** to search, or choose **Filter** to narrow the list by update source. The heading shows how many rows match. The tabs keep their totals. In a wide window, use the arrows in **App details** to move between visible apps. Selecting a row keeps your checkboxes intact.

| Action | What happens |
| --- | --- |
| **Update** | Start the update for this app. By default, you review the version change and confirm first. |
| **Update in Store** | Microsoft Store opens so you can finish the update there. If the Store confirms an update without giving its version, the **Available** column says **Confirmed**. |
| **Open Firefox**, **Open Resolve**, **Open Edge**, **Open Chrome** or **Open G HUB** | Open the verified desktop app to use its built-in updater. **App details** shows which menu to use. Choose **Check now** afterward. |
| **Check Firefox** | If Upracadabra can’t verify a local launcher, the link opens Mozilla’s instructions. In Firefox, choose **Help → About Firefox** to check this copy. |
| **Update guide**, **Downloads**, **Release page** or a publisher’s site | Follow the publisher’s instructions for that app. |

When the list includes both batch updates and individual actions, headings separate the two groups. Uncheck any apps you want to leave out. **Review** counts only the checked apps in the current search and filter. Clearing a filter restores the other apps and their checkbox choices. **Update plan** shows the order and any preparation instructions.

The final review shows what can run. Check the list before you confirm. Narrow windows use a dialog for review, progress and results. For a long queue, scrolling pauses automatic tracking. Choose **Follow current** to resume.

WinGet handles Python updates when it recognizes the installation. A verified Python 3.14 patch can run in a batch. Close apps using that interpreter first. The review tells you when the update applies to all users.

For a traditional 64-bit Python 3.15 installation shared by all users, Upracadabra can also offer **Update** when WinGet has missed the installed version. Upracadabra checks the existing files, Python’s release list and WinGet’s installer details. Choose this update individually and close apps using Python 3.15. The signed Python installer may ask for Windows approval more than once.

If the installation or the matching update can’t be verified, choose **Release page** to review the publisher’s options. Upracadabra keeps different Python versions separate.

When WinGet can’t match an installation, the desktop edition can offer two more individual updates. The Store edition uses the publisher links for both.

- **NVIDIA App** checks the installed app, downloads the exact x64 release from NVIDIA and verifies its signature and product version. Finish in NVIDIA Setup. Graphics drivers are separate.
- **Visual Studio Build Tools 2026** uses the installed Visual Studio Installer for a verified Stable installation in the default location. Finish any builds first. Microsoft selects the latest Stable release, which may be newer than the one scanned.

If setup opens another window and exits early, finish there and select **Check now**. Upracadabra only reports **Updated** after confirming the new version for the same installation.

If you need to finish in the app, Upracadabra checks the standard installation and its publisher signature before offering **Open**. If the check fails, use the publisher link where available. A Firefox **Reference** is a reason to check the installed channel, not a confirmed update.

Back up your projects before updating DaVinci Resolve. Choose **DaVinci Resolve → Check for Updates** or use the publisher’s download for your edition. Upracadabra checks the same major version across both editions. Windows SDK checks stay on your build series. If you use Visual Studio Installer to manage the SDK, update Build Tools first and check again.

**Scan coverage** includes hidden items. It groups shared components and device software separately when their owner can be identified. The copied report includes the number of desktop and packaged registrations for which the Store returned a status, including those already current.

Windows may keep multiple versions of a shared framework. For Windows App Runtime 1.x, Upracadabra checks Microsoft’s published package builds against the matching WinGet release. If that release is installed for the same architecture and scope, turn on **Show components and unchecked apps** in **All apps** to see earlier copies. **Technical details** includes the Windows build number. This comparison never authorizes an installation.

Another updater may change an app after you scan. If Windows can no longer confirm the installation during review, Upracadabra skips it and marks the previous version **Last seen** in app details. Select **Check now** to see what is currently installed. This starts a scan without installing anything.

Store checks run alongside other sources. The scan shows the current step and elapsed time. Results appear after Upracadabra has matched the records and checked for duplicates.

The Store can leave an update off its list. Upracadabra checks unlisted apps individually when Windows can identify them. A previous offer moves an app up the queue. Only a fresh result can put it in **Updates**. Open **Scan details (partial)** to see how many checks timed out or whether the list was unavailable. Use **Check now** to try again.

Expand **Scan time** to see how long the Store list and individual app checks kept you waiting after other comparisons finished. A Store match is only one way to check an app. WinGet or a publisher may have a result for the same installation.

## Confirm an update

You can hide the progress window. If an installer seems to have stopped, check the taskbar or press **Alt+Tab** for a prompt. Approve it only if you recognize the app and publisher.

After a WinGet update, Upracadabra checks the installation you approved. If Windows needs time to register the new version, Upracadabra retries the check without running the installer again.

- **Updated** means the new version was confirmed. The app removes the offer without another full scan.
- **Skipped** means no installer started for that item. Open its result to see what needs attention.
- **Not active yet** or **Check needed** means the installed version still needs confirmation. Close the app and select **Check now** before retrying.
- **Restart required** means you should save your work and restart Windows. Then select **Check now**.

Unresolved updates stay out of the batch. Use **Check now** after updating through the Store or a publisher, too.

## Settings and privacy

**Settings** saves each change immediately. Turn on **Dark mode** for a darker interface. Windows high contrast overrides both themes. Turn off **Scan when Upracadabra opens** to open **Saved apps** instead. The saved list keeps related entries together when the last scan recorded their relationship. You can still find each version by searching or opening app details. **Check now** checks every registration again before enabling updates.

**Confirm individual updates** is on by default. Turn it off to let a single **Update** click start an eligible update. Save your work first. **Review** still opens the plan even for one app. New terms, changes that need approval and unresolved previous attempts still require review. Windows and publisher installers can also ask for permission.

**Play animations** controls the header lights in both themes. They pause while a dialog is open or the window is inactive, minimized or too narrow for the artwork. Windows animation and high contrast settings take precedence.

Every scan checks WinGet and supported publishers. **Check the Microsoft Store** is on by default. If the Store catalog requires an agreement, Upracadabra asks before the first scan. **Decline** turns off both packaged and desktop Store checks. You can turn them back on in **Settings**. If the terms change, Upracadabra asks again.

Open **About → Privacy** to read [how update checks use your data](PRIVACY.md) offline. The notice comes with your installed version. GitHub issues are public.

When a dialog has only a **Close** button, you can also press **Esc** or click the dimmed area outside it. While a scan is running, select **Cancel** to stop it.

## Update Upracadabra

Both desktop previews and stable installations check [GitHub Releases](https://github.com/JRFworks/upracadabra/releases) during a scan. **Check now** works even when startup scanning is off. A newer stable release with a matching Windows x64 installer and manifest appears in **Updates**. Choose **Update** for Upracadabra separately. Setup closes Upracadabra to finish. The app checks the file size, checksum, product, version and trusted Windows signature before launching Setup.

If your installed version is newer, you can see the published version in **All apps** under Upracadabra. The app never offers a downgrade. Branch commits and private builds are excluded. If there’s no published release yet, use the installer supplied for testing.

Microsoft Store manages the Store edition. When Store checks are enabled, a confirmed update for that package appears with **Update in Store**.

## Build from source

Use Windows x64, Git and the .NET 10 SDK. For live desktop checks, install Microsoft App Installer (WinGet). Windows policy and service availability can limit coverage.

```powershell
git clone https://github.com/JRFworks/upracadabra.git
cd upracadabra
dotnet build src/Upracadabra.App -c Release -r win-x64
dotnet test tests/Upracadabra.Tests -c Release -r win-x64
dotnet run --project src/Upracadabra.App -c Release -r win-x64 --no-build
```

Launching the app starts a real scan by default. Run tests from a regular Windows terminal without administrator privileges. Some tests verify that Windows refuses privileged operations. To remove a local build, close it and remove the build folder. If you used Setup, uninstall through **Settings → Apps → Installed apps**. Local preferences and recovery data are kept separately.

### One source, two Windows packages

The stable branch is `main`. Test the next version on `dev`. A release uses the same reviewed commit for both Windows formats. Keep build logs, inventories, signing keys, Partner Center data and binaries outside Git.

After a preview passes testing, set the project version and its matching test to the stable version. Verify both formats, then fast-forward `main` to the tested `dev` commit. Confirm the branches match and both Windows checks pass. Signing and publishing are separate steps.

| Format | Updates to Upracadabra | Updates to other apps |
| --- | --- | --- |
| Desktop | Signed Setup releases | WinGet and reviewed desktop actions. Some require Windows approval. |
| Microsoft Store | Managed by the Store | WinGet runs as the current user. An installer may request permission. Apps requiring a privileged caller need an external update. |

Use separate build output folders when passing `--artifacts-path`. Test the packaged policy with `dotnet test tests/Upracadabra.Tests -c Release -r win-x64 -p:Distribution=Store`. A Store build uses Windows package storage and needs to be packaged to launch.

### Check a release candidate

The [Windows build](.github/workflows/windows.yml) checks the public history, runs tests and builds the app on GitHub Actions. It has read-only repository access and publishes no binaries.

Run these checks from a clean checkout with the full public history, PowerShell 7.2 or newer and Python 3.12 or newer.

```powershell
python -I -B tests/privacy_tests.py
python -I -B scripts/privacy.py source
./tests/Upracadabra.Tests/PackScriptContractTests.ps1
```

For a local Store test, use `./scripts/Pack-Store.ps1 -Lab` with the Windows SDK 10.0.26100.0 installed. The script checks the complete payload and the MSIX contents. Only test this unsigned package in an isolated Windows 11 x64 environment with its own test signing certificate. A submission build requires `-PartnerIdentity` pointing to an external JSON file with the exact reserved Name, Publisher, PublisherDisplayName and DisplayName, plus an explicit four-part `-PackageVersion` ending in zero. Packaging does not publish or sign anything.

For maintainers, `./scripts/Pack.ps1 -Candidate` prepares a local, unsigned installer with Inno Setup 7 and the pinned .NET 10.0.16 runtime. Add `-Dev` for a preview. The desktop preview upgrades the same installation and keeps the same preferences. To go back to a lower version, uninstall the preview first. The script expects reviewed inputs and project attribution throughout the release history. It refuses to overwrite prior builds. Keep generated files, diagnostics and machine data out of commits. Use synthetic fixtures for contributions.

## Code signing policy

Official Windows installers require trusted code signing and manual approval. We’re exploring [SignPath Foundation](https://signpath.org/terms) for signing. No signing provider has approved this project yet.

[JRFworks](https://github.com/JRFworks) maintains the source, reviews contributions and approves releases. Signing requests must come from a reviewed build of this repository. Third-party binaries retain their own signatures. See the [privacy policy](PRIVACY.md) for network services and local data.

## License

© 2026 JRFworks. Upracadabra is available under the [MIT license](LICENSE.txt). Third-party components retain their own [licenses](LICENSES/third-party) and [notices](THIRD-PARTY-NOTICES.txt).
