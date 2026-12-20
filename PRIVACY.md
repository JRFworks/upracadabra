# Privacy and update checks

[Back to the user guide](README.md)

## What Upracadabra saves on your PC

Upracadabra stores your settings, consent choices, last scan and update recovery records in your Windows account’s local application data folder. These records can contain app names, versions, identifiers and installation paths. Recovery records help Upracadabra determine whether an interrupted update needs attention.

## Which services are contacted

| Service | How Upracadabra uses it |
| --- | --- |
| WinGet | Checks installed packages against the Windows Package Manager catalog and runs updates you approve. An installer may come from the app publisher. |
| Microsoft Store | Windows may share your region, app names, IDs and versions with Microsoft to match apps. Review **Microsoft Terms** when prompted. |
| Publishers | Checks supported release feeds and GitHub projects. A request can reveal which product you’re checking. |
| GitHub | Provides public package information and selected publisher releases. The standalone edition may also check this repository for Upracadabra releases. Microsoft Store manages updates to the Store edition. |

For supported Office and Python installations, Upracadabra reads public release lists. It compares versions and channels locally. Neither lookup sends your product codes or installed versions.

For supported Visual C++ runtimes, Upracadabra may read up to 512 KB of a Microsoft installer in memory to check the version. That check doesn’t save or run the installer.

You can turn off **Check the Microsoft Store** and **Check publishers for updates** in **Settings**. Turning off **Check for updates at startup** lets you start scans manually.

Network requests disclose your IP address to the receiving service. See the privacy statements for [Microsoft](https://privacy.microsoft.com/privacystatement) and [GitHub](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement). Other publishers apply their own policies when you check their feeds, open their websites or run their installers.

## Reporting a problem

Anyone can read a public GitHub issue. Describe what you selected, what you expected and what happened. Use an example app name if the real one is sensitive.

Keep account names, email addresses, device names, file paths, package identifiers, credentials and full app lists out of reports. Leave out raw logs, scan exports and recovery records. If a screenshot is useful, crop it to the affected control and check the image for private details before posting.
