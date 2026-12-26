#!/bin/sh
# Starts the app as the user and group in PUID and PGID, and gives them the config folder. When the container already has
# another user than root ("user:" in the compose file), the app runs as that one and nothing is changed.
set -eu

run=""
if [ "$(id -u)" = 0 ]; then
  PUID="${PUID:-1000}"
  PGID="${PGID:-1000}"
  # Only what has another owner, so this is quick when nothing changed. Not every share allows it; the check below tells.
  find "$ConfigDirectory" ! \( -user "$PUID" -group "$PGID" \) -exec chown "$PUID:$PGID" {} + 2>/dev/null || true
  export HOME=/tmp
  run="setpriv --reuid=$PUID --regid=$PGID --clear-groups"
fi

if ! $run test -w "$ConfigDirectory"; then
  echo "The config folder can't be written to by $($run id -u):$($run id -g) (user:group)." >&2
  echo "Set PUID and PGID to the user and group that own the folder, or make them the owner." >&2
  exit 1
fi

exec $run dotnet /app/DeveMediaManager.dll "$@"
