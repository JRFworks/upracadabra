# Upracadabra!

*Because “Appracadabra” was taken.*

Check for Windows app updates in one place. Upracadabra compares installed versions with WinGet, Microsoft Store and supported publishers. You choose what to install.

**Windows x64 · Documentation only**

There’s no public installer yet. This repository contains the user guide, privacy information and a place to [report a problem](https://github.com/JRFworks/upracadabra/issues/new?template=bug_report.md).

## Check for updates

Select **Check now**. The **Updates** tab lists available updates. Use **All apps** to find an installation even when its update status is unknown.

| Action | What happens |
| --- | --- |
| **Update** | Review the version change and any apps you need to close. Confirm to start the WinGet update. |
| **Update in Store** | Microsoft Store opens so you can finish the update there. The Store sometimes reports an update without a version number. |
| **Update guide** or **Release page** | Follow the publisher’s instructions for that app. |

The batch button counts only updates Upracadabra can run directly. For example, if three apps have **Update** and one has **Update in Store**, the batch includes three apps.

## Confirm an update

After a WinGet update, Upracadabra checks the installation you approved. If Windows needs time to register the new version, Upracadabra retries the check without running the installer again.

If you see **Not active yet** or **Check needed**, follow any restart instructions, then select **Check now** before trying again. Use **Check now** after updating through the Store or a publisher, too.

## Settings and privacy

In **Settings**, choose whether to check at startup, check the Microsoft Store, check publishers or play animations. WinGet stays on and requires Microsoft App Installer.

Read [how update checks use your data](PRIVACY.md) before sharing a report. GitHub issues are public.

© 2026 JRF Works, LLC · [Personal-use license](LICENSE.txt)
