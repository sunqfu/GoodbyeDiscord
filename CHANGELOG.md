# Changelog

## 2.1.3 - 2026-12-26

### Improved
- Diagnostic exports redact user paths, machine names, and security identifiers from both the summary and included log files.
- Portable rollback stages the current files and restores the previous file set as one recoverable operation.
- GoodbyeDPI startup now fails closed if process containment cannot be established, and targeted mode rejects an empty or invalid host list.
- Startup cleanup preserves portable rollback backups.
- The setup wizard's optional Launch action runs with the installer's elevated credentials, avoiding the post-install Win32 740 error.
- A legacy portable ZIP asset is included so the reissued v2.1.1 and v2.1.2 updaters can discover v2.1.3.
- Windows CI now runs the focused tests and validates a self-contained release publish.

## 2.1.2 - 2026-12-25

### Added
- Portable and setup package-aware automatic updates.
- Setup package launch flow for installed builds.
- Resumable update downloads with range support and hash verification.
- Network and Windows resume detection for automatic DNS refresh and reconnection.
- Manual connection health check.
- Recent profile search history.
- Portable update rollback through preserved `.gdold` backups.
- More descriptive WinDivert and GoodbyeDPI startup errors.
- Readable `SHA256SUMS.txt` checksum publishing.

### Changed
- Automatic updates no longer install silently while starting from Windows autostart.
- Portable and setup assets use stable release names without changing executable filenames.
- Updates require an explicit confirmation before closing the app or starting setup.

## 2.1.1 - 2026-12-25

### Added
- Windows setup installer and fully extracted portable package.
- A readable `SHA256SUMS.txt` checksum list for setup and portable releases.
- Real-time connection health check for Discord endpoints.
- Named target profiles for Discord, gaming, and social sites.
- Diagnostic ZIP export containing app configuration, system summary, and recent sanitized logs.
- Keyboard shortcuts: `Ctrl+T` toggles the connection, `Ctrl+,` opens settings, and `F11` minimizes to the tray.
- Official GitHub Releases update feed for `sunqfuu/GoodbyeDiscord`.
- SHA-256 checksum generation for release archives.
- Optional Authenticode signing support in the release build script.
- Additional Turkish and English localization strings.

### Improved
- The connection status now reports healthy or degraded service.
- Settings now include target profile selection and live status details.
- Release documentation now reflects the 2.1.1 package and checksum workflow.

### Security
- Diagnostic exports sanitize log lines and do not include passwords or custom credential fields.
- Updates remain restricted to allowlisted HTTPS GitHub hosts and SHA-256 verification.
