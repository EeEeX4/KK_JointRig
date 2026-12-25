#!/usr/bin/env bash
# Use the same compiler, source tree and output as the Windows build.
set -eu
cd "$(dirname "$0")"
# Let Windows PowerShell find its own modules when launched through Git Bash.
unset PSModulePath
exec powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./build.ps1
