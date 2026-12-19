Henkan: policies for administrators

Henkan reads its policies every time it starts, which includes every conversion started from the
Explorer menu, and every 15 seconds while it runs, so an open window follows a change without a
restart. The Explorer menu is written by Henkan, so it follows a change once Henkan has run.

FIXED SETTINGS (people cannot change them, the app shows them locked)
  HKLM\SOFTWARE\Policies\Henkan        checked first
  HKCU\SOFTWARE\Policies\Henkan        used for anything the machine key leaves open

DEFAULT SETTINGS (apply until a person picks their own value, and can always be changed)
  HKLM\SOFTWARE\Policies\Henkan\Recommended
  HKCU\SOFTWARE\Policies\Henkan\Recommended
  HKLM\SOFTWARE\Henkan\Defaults
  HKCU\SOFTWARE\Henkan\Defaults
  The first one holding a value wins. A person's own choice stays when a default changes later.

USING GPO
  1. Copy Henkan.admx to \\<domain>\SYSVOL\<domain>\Policies\PolicyDefinitions
     (or C:\Windows\PolicyDefinitions on a single machine).
  2. Copy the en-US, de-DE and it-IT folders next to it, keeping their Henkan.adml files inside.
  3. Find "Henkan" under Administrative Templates, for computers and for users.
     "Fixed settings" and "Default settings" hold the same list.

USING GPP (Group Policy Preferences) OR A SCRIPT
  Add Registry items under Preferences > Windows Settings > Registry, using the keys and value
  names here. This lets you use item-level targeting (by group, site, OS and so on).
  For a fixed setting write to SOFTWARE\Policies\Henkan. For a default that only the first
  deployment should set, write to SOFTWARE\Henkan\Defaults with the action "Create".
  Numbers can be REG_DWORD or REG_SZ. Preferences stay in the registry after the item is removed
  unless you tick "Remove this item when it is no longer applied".

  The same from PowerShell, as an administrator:
    New-Item 'HKLM:\SOFTWARE\Policies\Henkan' -Force
    Set-ItemProperty 'HKLM:\SOFTWARE\Policies\Henkan' ProgressDisplay 1 -Type DWord
    Set-ItemProperty 'HKLM:\SOFTWARE\Policies\Henkan' MenuEntries '\\server\share\henkan\entries.json'

VALUES
  Name                    Type      Meaning
  MaxParallelConversions  DWORD     1 to 64: how many files are converted at once. Without a value, half the
                                    logical processors
  DefaultOutputPath       SZ        where results go, for menu entries created from now on. A path template
                                    such as {inputDir}\converted\{inputName}.{outputExt}; {inputDir},
                                    {inputName}, {inputExt} and {outputExt} work
  DefaultConflict         DWORD     for menu entries created from now on, when the result already exists:
                                    0 rename with a number, 1 overwrite, 2 skip the file, 3 report an error
  WriteJobLogs            DWORD     0 off, 1 each conversion writes its tool's output to
                                    %LOCALAPPDATA%\Henkan\logs\jobs
  VerboseLogging          DWORD     0 off, 1 the application log in %LOCALAPPDATA%\Henkan\logs also records
                                    detail for tracking a problem down. Off without a value
  ProgressDisplay        DWORD     how a conversion from the Explorer menu shows itself: 0 stacked cards in a
                                    screen corner, 1 a floating window, 2 a Windows notification, 3 nothing
                                    unless it fails. A failure is always shown
  ToastCorner             DWORD     where the cards stack: 0 top left, 1 top right, 2 bottom left, 3 bottom right
  ProgressDelay           DWORD     0 to 10000 milliseconds: a conversion that finishes within this time is never
                                    shown. 600 without a value
  ToastLinger             DWORD     500 to 60000 milliseconds a finished card stays up. 2500 without a value
  StayOpenWhenFinished    DWORD     0 off, 1 progress stays up until dismissed even when everything worked
  CheckForUpdates         DWORD     0 off, 1 on: Henkan looks for a new version on GitHub when it starts and
                                    every few hours. Off, it only looks when a person asks. On without a value
  AutoInstallUpdates      DWORD     0 off, 1 on: a new version is downloaded, checked and installed in the
                                    background once no conversion is running. Windows asks for administrator
                                    approval, because the installer needs it. Off without a value. Needs
                                    CheckForUpdates; with that off, nothing is installed by itself
  UpdatePreReleases       DWORD     0 off, 1 on: releases GitHub marks as pre-release are offered too. Off without a
                                    value
  Theme                   DWORD     0 follow Windows, 1 dark, 2 light
  ToolPaths               MULTI_SZ  one line per tool, tool=path. Tools: ffmpeg, ghostscript, sevenzip,
                                    libreoffice, or the id of a tool someone added. A REG_SZ works too, with the
                                    lines separated by |. Environment variables work. A path set here beats the
                                    copy that comes with Henkan and the one on PATH. Fixed, people can still set
                                    paths for the tools it does not name
  MenuEntries             SZ        a JSON file of menu entries, see MENU ENTRIES below. Environment variables work

LOCKS (under the fixed keys only: DWORD, 1 turns it on)
  DisableOwnMenuEntries   The Explorer menu shows only the entries of a fixed MenuEntries. People's own
                          entries are kept but not shown, and none can be added or changed. Without a fixed
                          MenuEntries this leaves the menu empty.
  DisableUpdates          Henkan does not look for updates or install them, not even from Settings, and the
                          update settings show locked. Use it when you deploy new versions yourself. It beats
                          CheckForUpdates, AutoInstallUpdates and UpdatePreReleases, fixed or not.
  DisableCustomTools      Tool definitions people wrote, in %LOCALAPPDATA%\Henkan\backends, are not loaded,
                          and none can be added or copied. The built-in tools work as usual.

UPDATES
  Henkan installed by its Setup updates itself from the releases of github.com/MyDrift-user/henkan, which
  Settings under About and updates shows. A copy deployed as an MSIX package by a deployment tool, and a build run
  from a folder, never update themselves: the deployment tool does that, and Settings says so.
  An installer is run only if its SHA-256 matches the checksum list the release carries, that list is signed
  with Henkan's release certificate, and the installer itself is signed with it. Anything else is refused and
  nothing is installed. Releases before 0.0.3 have neither, and are checked against the hash GitHub lists.
  An update is never installed while a conversion is running. Failing to reach GitHub is retried later with
  a growing pause and shown nowhere unless a person asked.
  To roll out versions yourself, set DisableUpdates. To let people update but not decide when, fix
  AutoInstallUpdates to 1. Fixed values beat what a person chose in Settings, and show there with a lock.

MENU ENTRIES
  MenuEntries names a JSON file in the format of %LOCALAPPDATA%\Henkan\presets.json, for example on a
  share every user can read. The easiest way to make one is to set up the entries on one PC in
  Henkan's Conversions page, then copy that PC's presets.json and delete what you do not want to deploy.

  Fixed:      everyone gets these entries in their Explorer menu, locked. They show on the Conversions
              page with a lock and cannot be changed or removed there.
  As default: the entries are copied once into each person's own entries. People can change or delete
              them; one they delete is not added again, and one they changed keeps their change when the
              file is updated later. A new entry added to the file reaches everyone the next time Henkan runs.

  Each entry names its conversion as "targetKey": "tool/conversion", such as "ffmpeg/mp3" or
  "pipeline/text-pdf". henkanc targets lists every one. An entry whose tool is not installed on a PC
  stays out of that PC's menu.

Each person's own choice is kept underneath a fixed setting and comes back if the policy is removed.
