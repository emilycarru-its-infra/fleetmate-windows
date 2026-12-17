<!-- BEGIN public-repo (synced from the Projects hub agents/ — do not edit here; edits are reverted on the next sync) -->
# Agent standards — public repository

Rules that apply to **every** agent working in this repository, codex and Claude alike. This is
the managed `public-repo` block; its source of truth is `agents/scopes/public-repo.md` in the
maintainers' internal hub, and editing it here is reverted on the next sync. A repo's own
`AGENTS.md` (outside these markers) may add to it.

## This repository is public

Everything committed here is public and permanent: the code, the commit messages, the pull
request titles and bodies, the issues, the wiki, and the edit history of all of them. A
correction does not retract what was published — an edited pull-request body remains in GitHub's
edit history, and a rewritten commit remains in every fork, clone and API response.

Some contributors also work in a **separate private environment** where this software is
deployed. Nothing from that environment belongs here. Before writing a commit message, a pull
request, an issue or a code comment, check the remote (`git remote get-url origin`) and, if it is
`github.com`, treat everything below as binding.

**Never publish, in any file, message, comment or fixture:**

- Machine, server or workstation names, and any internal hostname or DNS domain
- Internal URLs, file shares, deployment paths, and the accounts used to reach them
- Names of staff, students, colleagues or vendor contacts — including first names alone
- References to an internal issue tracker, its identifiers, or links into it
- Asset tags, serial numbers, user names, or anything drawn from an inventory system
- Certificate subjects, tenant identifiers, organization names, and licence keys
- Which software titles are deployed, where, or in what quantity
- Internal discussions as a source — "as agreed in the meeting", "as discussed in chat"

**Write for a reader with no access to any of that.** This is a quality rule as much as a
disclosure one: a bug report that describes the *failure mode* is more useful than one that
describes the site it was noticed on. "A workstation re-hashing a ~9 GB cached package on every
run" tells a stranger what is wrong; a hostname tells them nothing they can act on. Where a real
value is genuinely needed for the software to run, put it in configuration or an environment
variable with a neutral default — never hardcode it.

If you find published material that breaks these rules, do not quietly delete it: report it to
the maintainers, because assessing the exposure matters more than tidying the file.

## Agent instructions live in `AGENTS.md`

`AGENTS.md` is the one filename codex, Copilot, Cursor and Claude Code all read — Claude Code
since 2.1.277, which reads it in any directory that has no `CLAUDE.md` of its own. So this repo
carries no `CLAUDE.md`: a leftover one wins over the `AGENTS.md` beside it and silently shadows
it. Put repo-specific guidance below the managed block in this file, and never in a second file
that only one tool reads.

## Issues and tracking

**Work in this repository is tracked by GitHub issues in this repository.** Reference them as
`#<n>`, and close them from a pull request body with `Closes #<n>`.

Do not reference an internal tracker in a commit, pull request, issue or release note. Such
identifiers resolve nowhere for a public reader, communicate nothing, and disclose the shape of a
private backlog. If work needs tracking and no issue exists, open one (`gh issue create`) stating
the problem in public terms.

## Working agreement

1. **Start in a worktree off `origin/main`** — never branch off local `main`, which is routinely
   stale:

       git fetch origin main
       git worktree add .worktrees/<name> origin/main

   Worktrees live at `./.worktrees/<name>` inside the repo, excluded by `.gitignore`. Name
   branches `<type>/<slug>` — type being one of `feature`, `fix`, `chore`, `ci`, `docs`.

2. **Work and verify** in that worktree. Build and run the test suite before shipping, and say
   plainly in the pull request what you ran and what the result was, including pre-existing
   failures you did not cause.

3. **Ship**: commit with a descriptive, imperative subject, push the task branch, then open a
   pull request or append to the existing one for that branch — check first, never duplicate.

4. **Never push `main`/`master` directly.** The pull-request merge is what lands work.

5. **Clean up on merge**, without being asked — remove the merged branch, its stale tracking ref
   and its worktree, and say what was removed.

Commit subjects stay plain prose — no emoji, no `Co-Authored-By` trailers, no bracketed tags such
as `[hotfix]`, and no assistant session links or `Claude-Session:` trailers. Keep commits focused;
never commit test or debug artifacts, secrets, `*.env*`, `*.pem`, or credential files.
<!-- END public-repo -->

# FleetMate for Windows development guide

## Build and test

FleetMate for Windows is a .NET solution (`FleetMate.sln`): the CLI, the WinUI 3 desktop app
(`FleetMate.WinUI`), the shared core library and the test project. `FleetMate.GUI` (WPF) still builds
in the solution but nothing ships from it. Build it with the repository script:

    .\build.ps1

Run the test suite before shipping:

    dotnet test FleetMate.Tests

`.\build.ps1 -Publish` produces the self-contained `publish\fleetmate.exe`. Packaging and
signing (`-Sign -PkgOnly`) belong to the release path, which runs only when a release is asked
for — a merged pull request is not a release.

## TicketsMate edition

TicketsMate is the same desktop app limited to the Tickets tab. `dotnet build FleetMate.WinUI/FleetMate.WinUI.csproj -p:Edition=TicketsMate` builds it as `TicketsMate.exe` (FleetMate's exe is `fleetmate-gui.exe`); the MSIs package the whole WinUI publish folder, with the exe at the top of the install folder, and the inbox helper's Run entry starts that exe with `--inbox-agent`. The exe's `FleetMateEdition` assembly metadata selects the edition at run time (`FleetMate.Core/Config/AppEdition.cs`); TicketsMate keeps its own `HKCU\SOFTWARE\TicketsMate` settings, `SOFTWARE\Policies\TicketsMate` policy key, `%USERPROFILE%\.ticketsmate` folder and single-instance lock. `build.ps1 -Msi` also builds `TicketsMate.Installer`, and the release workflow publishes `TicketsMate-<arch>-<version>.msi` beside FleetMate's on every tag. Every change lands here.

## InfraMate and ArchMate editions

InfraMate (Development, Projects, Inventory, Identity, Tenant, Servers, Network) and ArchMate (Development, Projects, Applications, Architecture, Data & IR) follow the Mac apps of the same names. Development and Projects are FleetMate's pages; every other tab is a placeholder that says what it will show, and is not a module, so search, hidden modules and Recent Activity pass it by. InfraMate's Inventory and Identity are placeholders too, never FleetMate's pages, which can write. Each opens `<scheme>://<tab>` (`inframate://identity`, `archmate://data-ir`) and the Development and Projects links in its own scheme, keeps its own `.inframate` or `.archmate` folder, `Logs` folder, registry keys and single-instance lock, reads no machine-wide config, shares no TeamDynamix session and has no inbox helper. They build with `-p:Edition=InfraMate` or `-p:Edition=ArchMate`. Neither has an installer yet, so `build.ps1` and CI's stamp check leave them out, and `scripts/winui-qa.ps1` captures their tabs and Settings briefly.

### Adding an edition

An edition is data, so a new focused edition is a short, mechanical change:

1. Add its name to `KnownEditions` in `Editions.props`, and to `InstalledEditions` once it ships an installer. MSBuild's `CheckEdition` target and `build.ps1`, `scripts/winui-qa.ps1` read the lists from there (`scripts/Get-Editions.ps1`, with `-Installed` for the second).
2. Add a definition beside the others in `FleetMate.Core/Config/AppEdition.cs` and append it to `AppEdition.All`: name, link scheme and what its links open (`LinkRoutes`), user folder name (`.name`), log folder, tagline, its tabs in order (`TabList`: `EditionTab.Module` for a module's page, `EditionTab.Placeholder` with a summary and detail lines for a tab with none) and launch tab, modules kept, sign-in systems, setup steps, optional Settings sections, inbox helper exe name (or none) and welcome text. Leave a field unset to inherit FleetMate's behaviour.
3. Add `Assets\<Name>.ico` (16 to 256 px) to `FleetMate.WinUI`, and to `FleetMate.GUI` only if the WPF app is built as the edition.
4. Add the edition's per-edition pins to `FleetMate.Tests/AppEditionTests.cs` or `TabEditionTests.cs`; `TabEditionTests` also checks `Editions.props` against `AppEdition.All`.
5. Add an installer project and release/CI steps only if it ships as an MSI of its own, as `TicketsMate.Installer` does; the build uses `-p:Edition=<Name>` and produces `<Name>.exe`.

Code asks the definition (`HasTab`, `KeepsModule`, `HasSettingsSection`, `HasAgentTerminal`, `TdxPeers`, `AppTabs.Describe`) rather than naming an edition, so no other file needs to change.

## Parity with FleetMate for Mac

FleetMate ships on macOS and Windows with the same features. A change that adds or alters a
feature here names its Mac counterpart issue, or opens one, so the two apps stay in step.

## Lightweight editing

Use anchored popovers for session names, section names and other lightweight naming edits.
Do not open modal naming dialogs. Focus and select the current text; Return saves, Escape
cancels, and clicking away dismisses the editor.

## Insights layout

Adjacent summary cards share the same height. Ranked rows distribute through the available
vertical space so shorter lists use their card instead of leaving an unused lower section.

Repository Insights history always reads `refs/remotes/origin/main`, never the checked-out
branch or local `main`. A missing remote ref is an error; do not silently fall back to HEAD.

## TeamDynamix sign-in

Sign-in is silent, and the window opens only when someone clicks Sign In, as on FleetMate for
Mac. The window and the background inbox helper keep the TeamDynamix token alive the same way:
they renew it two hours before expiry, first by taking a fresher session another process saved
(the other of the two, or the other edition), then by HTTP Negotiate, then by the hidden WebView2.
Failures are retried after 1, 5 and 15 minutes, then every 15, and at once on wake, unlock and
network changes. Every run of the sign-in chain holds the renewal lock (`TdxRenewalLock`, a file
in FleetMate's local data folder shared by both editions), so no two processes sign in at once.
One that finds the lock held waits for it and adopts the session the winner saved instead of
signing in itself. Saves replace the session file in one step and never replace a session for
the same account and tenant that lasts longer. When renewal keeps failing with no usable token,
Tickets shows a Sign In banner. The sign-in window never blocks the UI, fills in the account,
closes when a token arrives and times out after three minutes. The rules live in
`TdxSessionPolicy`, `TdxRenewalLock` and `TdxSessionCache`, so change them there, with their
tests, rather than in the GUI.
