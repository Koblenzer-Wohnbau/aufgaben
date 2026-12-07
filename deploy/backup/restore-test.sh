#!/usr/bin/env bash
# =====================================================================
# Wiederherstellungstest: spielt die letzte Sicherung in eine WEGWERF-Datenbank
# ein und zählt die Datensätze. Berührt die laufende Datenbank nicht.
#
#   sudo bash deploy/backup/restore-test.sh
#
# Nimmt die letzte Sicherung von dort, wohin backup.sh sichert: aus restic, wenn
# /etc/aufgaben-backup.env eingerichtet ist, sonst aus backups/ im Installationsverzeichnis.
# =====================================================================
set -euo pipefail

ENV_FILE="${ENV_FILE:-/etc/aufgaben-backup.env}"
if [[ -f "$ENV_FILE" ]]; then
  set -a
  # shellcheck disable=SC1090
  source "$ENV_FILE"
  set +a
fi
AUFGABEN_DIR="${AUFGABEN_DIR:-$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)}"

work=$(mktemp -d)
container="aufgaben-restore-test-$$"
trap 'docker rm -f "$container" >/dev/null 2>&1 || true; rm -rf "$work"' EXIT
umask 077

if [[ -n "${RESTIC_REPOSITORY:-}" ]]; then
  restic restore latest --host aufgaben --tag aufgaben --target "$work"
else
  BACKUP_DIR="${BACKUP_DIR:-$AUFGABEN_DIR/backups}"
  archive=$(find "$BACKUP_DIR" -maxdepth 1 -name 'aufgaben-*.tar.gz' 2>/dev/null | sort | tail -n1)
  [[ -n "$archive" ]] || { echo "Keine Sicherung in $BACKUP_DIR gefunden, zuerst backup.sh ausführen" >&2; exit 1; }
  tar -C "$work" -xzf "$archive"
fi
dump=$(find "$work" -name 'aufgaben-*.dump' | sort | tail -n1)
[[ -n "$dump" ]] || { echo "Kein Dump in der Sicherung gefunden" >&2; exit 1; }

docker run -d --name "$container" --network none -e POSTGRES_PASSWORD=test -e POSTGRES_USER=aufgaben -e POSTGRES_DB=aufgaben postgres:17-alpine >/dev/null
# Über 127.0.0.1 fragen: Beim ersten Start läuft kurz ein Hilfsserver, der nur am Socket lauscht und gleich
# wieder beendet wird. Wer den für bereit hält, landet mit pg_restore mitten im Neustart.
for _ in $(seq 1 60); do
  docker exec "$container" pg_isready -h 127.0.0.1 -U aufgaben >/dev/null 2>&1 && break
  sleep 1
done
docker cp "$dump" "$container":/tmp/restore.dump
docker exec "$container" pg_restore -U aufgaben -d aufgaben --no-owner /tmp/restore.dump

echo "Wiederhergestellte Sicherung: $(basename "$dump")"
for table in users projects tasks task_events templates; do
  count=$(docker exec "$container" psql -U aufgaben -d aufgaben -tAc "select count(*) from $table")
  printf '  %-12s %s\n' "$table" "$count"
done
echo "Wiederherstellungstest erfolgreich, Datum und Zahlen im Betriebsprotokoll festhalten."
