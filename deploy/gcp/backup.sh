#!/usr/bin/env bash
# Daily backup as the tidybox user: a consistent copy of the database while the app runs, plus the token keys.
# Keeps the 7 newest. The keys are not encrypted on Linux, so the archives stay mode 600 in a 700 folder.
set -euo pipefail
umask 077

data="$HOME/.local/share/Tidybox"
dest="$HOME/backups"
stamp=$(date +%Y%m%d-%H%M)
work=$(mktemp -d "$dest/.work-XXXXXX")
trap 'rm -rf "$work"' EXIT

[ -f "$data/tidybox.db" ] || { echo "no database yet"; exit 0; }
sqlite3 "$data/tidybox.db" ".backup '$work/tidybox.db'"
cp -a "$data/keys" "$work/keys"
[ -f "$data/client_secret.json" ] && cp -a "$data/client_secret.json" "$work/"
tar -czf "$dest/tidybox-$stamp.tgz" -C "$work" .

ls -1t "$dest"/tidybox-*.tgz | tail -n +8 | xargs -r rm -f
echo "backup $dest/tidybox-$stamp.tgz"
