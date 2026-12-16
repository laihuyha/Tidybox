#!/usr/bin/env bash
# Runs on the VM as root: sudo bash setup.sh <upload-dir>. deploy.ps1 uploads the files and calls it.
# Safe to run again: every step checks before it changes anything.
set -euo pipefail

src="${1:-/tmp/tidybox-upload}"
user=tidybox
home="/home/$user"
data="$home/.local/share/Tidybox"
root=/opt/tidybox
app="$root/app"

echo "== packages"
if ! command -v sqlite3 >/dev/null || ! command -v curl >/dev/null; then
  apt-get update -qq
  apt-get install -y -qq sqlite3 curl ca-certificates
fi

echo "== swap 2 GB (e2-micro has 1 GB RAM; claude needs ~300 MB per call)"
if ! swapon --show=NAME --noheadings | grep -qx /swapfile; then
  if [ ! -f /swapfile ]; then
    fallocate -l 2G /swapfile
    chmod 600 /swapfile
    mkswap /swapfile >/dev/null
  fi
  swapon /swapfile
fi
grep -q '^/swapfile ' /etc/fstab || echo '/swapfile none swap sw 0 0' >> /etc/fstab

echo "== user $user"
id -u "$user" >/dev/null 2>&1 || useradd --create-home --shell /usr/sbin/nologin "$user"
sudo -u "$user" mkdir -p "$data" "$home/backups"
chmod 700 "$data" "$home/backups"

echo "== Claude Code for $user"
if [ ! -x "$home/.local/bin/claude" ]; then
  sudo -u "$user" -H bash -c 'curl -fsSL https://claude.ai/install.sh | bash'
fi

if [ -f "$src/tidybox-app.tgz" ]; then
  echo "== app"
  rm -rf "$root/app.new"
  mkdir -p "$root/app.new"
  tar -xzf "$src/tidybox-app.tgz" -C "$root/app.new"
  chmod 755 "$root/app.new/Tidybox"
  rm -rf "$root/app.old"
  if [ -d "$app" ]; then mv "$app" "$root/app.old"; fi
  mv "$root/app.new" "$app"
fi

if [ -f "$src/client_secret.json" ]; then
  echo "== client_secret.json"
  install -o "$user" -g "$user" -m 600 "$src/client_secret.json" "$data/client_secret.json"
fi

echo "== services"
install -m 644 "$src/tidybox.service" /etc/systemd/system/tidybox.service
install -m 755 "$src/backup.sh" /usr/local/bin/tidybox-backup
cat > /etc/systemd/system/tidybox-backup.service <<EOF
[Unit]
Description=Tidybox daily backup

[Service]
Type=oneshot
User=$user
Environment=HOME=$home
ExecStart=/usr/local/bin/tidybox-backup
EOF
cat > /etc/systemd/system/tidybox-backup.timer <<'EOF'
[Unit]
Description=Tidybox daily backup

[Timer]
OnCalendar=*-*-* 03:30:00
Persistent=true

[Install]
WantedBy=timers.target
EOF
systemctl daemon-reload
systemctl enable --now tidybox-backup.timer >/dev/null

if [ -x "$app/Tidybox" ]; then
  systemctl enable tidybox >/dev/null
  systemctl restart tidybox
  sleep 5
  systemctl is-active --quiet tidybox && echo "tidybox is running" || { journalctl -u tidybox -n 40 --no-pager; exit 1; }
fi

rm -rf "$src"
echo "== done"
