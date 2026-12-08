#!/bin/bash
set -euo pipefail
export DEBIAN_FRONTEND=noninteractive LC_ALL=C

systemctl disable --now apt-daily.timer apt-daily-upgrade.timer unattended-upgrades.service
apt-get update
apt-get -o DPkg::Lock::Timeout=120 install -y --no-install-recommends ca-certificates gzip libgcc-s1 libicu74 libssl3t64 libstdc++6 tar zlib1g
apt-get clean
rm -rf /var/lib/apt/lists/*

printf '* soft nofile 65536\n* hard nofile 65536\n' > /etc/security/limits.d/99-veloce.conf
install -d -o ubuntu -g ubuntu -m 0755 /work

fastchess --version
ordo --version
/opt/veloce/worker/Veloce.Runner --help > /dev/null
/opt/veloce/worker/Veloce.Runner __install-books
while IFS= read -r id; do test -x "/opt/veloce/engines/$id/$id"; done < /opt/veloce/engine-ids
sudo -n -u ubuntu sudo -n /usr/bin/systemctl --version > /dev/null
sudo -n -u ubuntu sudo -n /usr/bin/systemd-run --version > /dev/null

rm -f /etc/systemd/system/veloce-deadline.{service,timer} /etc/systemd/system/timers.target.wants/veloce-deadline.timer
rm -f /etc/ssh/ssh_host_* /home/ubuntu/.ssh/authorized_keys /tmp/veloce-payload.tar.gz
cloud-init clean --logs
