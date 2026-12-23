#!/usr/bin/env bash
# Runs the opt-in real OS-vault test against a headless GNOME Keyring.
#
# Requires gnome-keyring, dbus-x11 and libsecret-tools installed. The caller
# wraps this script in `dbus-run-session` so the daemon, its temporary keyring
# and the test share a private session bus.
set -euo pipefail

export XDG_RUNTIME_DIR="$(mktemp -d)"
chmod 700 "$XDG_RUNTIME_DIR"
trap 'rm -rf "$XDG_RUNTIME_DIR"' EXIT

mkdir -p "$HOME/.cache" "$HOME/.local/share/keyrings"
password="transcribecppsharp-ci-vault-password"

# --unlock creates the login keyring when it is missing and unlocks it without a
# graphical prompt; --start lets the daemon own org.freedesktop.secrets before
# the test stores its first secret.
eval "$(printf '%s\n' "$password" | gnome-keyring-daemon --unlock --components=secrets)"
eval "$(printf '%s\n' "$password" | gnome-keyring-daemon --start --components=secrets)"

# Fail early with a clear message if the Secret Service is not ready.
printf 'canary' | secret-tool store --label='ci canary' service transcribecppsharp-ci key canary
[ "$(secret-tool lookup service transcribecppsharp-ci key canary)" = "canary" ]
secret-tool clear service transcribecppsharp-ci key canary

export TRANSCRIBE_OS_VAULT_TEST=1
dotnet test tests/TranscribeCppSharp.Voiceprint.Tests/TranscribeCppSharp.Voiceprint.Tests.csproj \
  -f net10.0 --no-restore \
  --filter "FullyQualifiedName~OsVaultSecretStoreRoundTripsWhenOptedIn" \
  --logger "console;verbosity=normal"
