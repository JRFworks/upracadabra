# Privacy and update checks

[Back to the user guide](README.md)

## What Upracadabra saves on your PC

Upracadabra stores your settings, consent choices, last scan and update recovery records in your Windows account’s local application data folder. These records can contain app names, versions, identifiers and installation paths. The saved list also remembers which entries were grouped together. Recovery records help Upracadabra determine whether an interrupted update needs attention.

Upracadabra reads local icons for visible apps. It checks Windows package records, installation details and the Windows Installer icon cache. It can read the icon from a registered program or its cached setup file without running it. Images stay in memory while the app is open. Icon lookup sends no app names or files to a web service.

The copy icon beside **Technical details** puts that app’s details on the Windows clipboard. The copy icon in **Scan details** copies counts, timings and scan status without the app list or raw warning text. Check the text for personal information before sharing it.

## Which services are contacted

| Service | How Upracadabra uses it |
| --- | --- |
| WinGet | Checks installed packages against the Windows Package Manager catalog and runs updates you approve. An installer may come from the app publisher. |
| Microsoft Store | Windows may share your region, app names, IDs and versions with Microsoft to match apps. Review **Microsoft Terms** when prompted. |
| Publishers | Checks supported release feeds and GitHub projects. A request can reveal which product you’re checking. |
| GitHub | Provides public package information and selected publisher releases. The standalone edition, including previews, checks this repository’s public releases and compares versions locally. Microsoft Store manages updates to the Store edition. |

For supported installations, Upracadabra reads public release lists or product pages from Microsoft (Office, Visual Studio Build Tools and Windows SDK), Python, NVIDIA, Logitech and Blackmagic Design. It checks the Build Tools release channel in local Visual Studio Setup data. These lookups compare versions locally and send no installed versions, product codes or installation paths. The requested page can identify the product.

For NVIDIA App and Visual Studio Build Tools, the desktop edition checks local installation records and signed files. If you approve an individual update, Upracadabra rechecks the publisher’s listing. For NVIDIA App, it downloads the requested version from NVIDIA into a temporary folder under your local app data. It verifies the signature and product version before opening setup and attempts to remove the file afterward. If setup is interrupted, files may remain. For Build Tools, it passes the installation path to Microsoft’s local Visual Studio Installer. Each publisher’s installer can contact its own services.

For eligible Python 3.15 updates, Upracadabra reads a public WinGet installer manifest from GitHub and verifies the existing installation locally. When you start the update, it downloads the matching installer from python.org. Those requests identify the target version. Upracadabra checks the file’s checksum and publisher signature before starting Python Setup. Windows checks whether the runtime is in use. Upracadabra never closes your Python processes.

For supported Visual C++ runtimes, Upracadabra may read up to 512 KB of a Microsoft installer in memory to check the version. That check doesn’t save or run the installer.

Each scan checks WinGet and supported publishers. Turn off **Scan when Upracadabra opens** in **Settings** to open the saved list without scanning. **Check now** starts a scan, including the standalone app’s release check.

**Check the Microsoft Store** is on by default. Upracadabra reads the Store catalog’s agreement information before scanning. When Microsoft requires an agreement, the app asks you to review it before the first scan and again if the terms change. Approval is saved for your Windows account on this PC and applies to future scans, including newly installed apps.

**Decline** turns off all Store checks. You can change this in **Settings**. Turning off Store checks removes Upracadabra’s saved approval. This does not change Windows or Microsoft Store settings. If Upracadabra cannot verify the terms, it skips the Store for that scan.

**Confirm individual updates** is on by default. If you turn it off, choosing **Update** can start an individual update immediately. Scanning never starts an installation. Turning off confirmation does not accept agreements or grant Windows permissions.

For supported apps with a built-in updater, Upracadabra checks local installation records, versions and publisher signatures. **Open** starts the verified app without passing any arguments. The app may contact its own services. A publisher link opens your browser. **Windows Update** opens Windows Settings.

Network requests disclose your IP address to the receiving service. See the privacy statements for [Microsoft](https://privacy.microsoft.com/privacystatement) and [GitHub](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement). Other publishers apply their own policies when you check their feeds, open their websites or run their installers.

## Reporting a problem

Anyone can read a public GitHub issue. Describe what you selected, what you expected and what happened. Use an example app name if the real one is sensitive.

Keep account names, email addresses, device names, file paths, package identifiers, credentials and full app lists out of reports. Leave out raw logs, scan exports and recovery records. If a screenshot is useful, crop it to the affected control and check the image for private details before posting.
