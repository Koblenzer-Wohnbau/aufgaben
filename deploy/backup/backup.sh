#!/usr/bin/env bash
# =====================================================================
# Sicherung der Aufgaben-Datenbank (dazu .env, secrets/, tls/ und die Nginx-Seite)
#
# Läuft ohne Einrichtung:
#   sudo bash deploy/backup/backup.sh
# Die Sicherung liegt dann lokal in backups/ im Installationsverzeichnis, nur für root lesbar, die
# letzten 14 bleiben. Das schützt vor einem missglückten Update oder einem Versehen, NICHT vor dem
# Verlust des Servers.
#
# Außer Haus und verschlüsselt mit restic, einmalig einrichten (Werte in /etc/aufgaben-backup.env,
# chmod 600). Sobald die Datei da ist, geht die Sicherung dorthin statt nach backups/:
#   RESTIC_REPOSITORY=sftp:backup@backup.example.de:/srv/restic/aufgaben   (oder s3:..., rest:...)
#   RESTIC_PASSWORD=<langes Passwort: getrennt aufbewahren!>
#   AUFGABEN_DIR=/opt/aufgaben    (optional, sonst das Verzeichnis, in dem dieses Skript liegt)
#
#   sudo -E restic init         # einmalig, mit geladenen Variablen
#
# Täglich per systemd-Timer oder cron, z. B.:
#   15 2 * * *  root  /opt/aufgaben/deploy/backup/backup.sh >> /var/log/aufgaben-backup.log 2>&1
#
# Für die lokale Ablage lassen sich Ort und Anzahl ändern: BACKUP_DIR, BACKUP_KEEP.
# =====================================================================
set -euo pipefail

ENV_FILE="${ENV_FILE:-/etc/aufgaben-backup.env}"
if [[ -f "$ENV_FILE" ]]; then
  set -a
  # shellcheck disable=SC1090
  source "$ENV_FILE"
  set +a
fi

# Installationsverzeichnis: aus der Datei, sonst zwei Ebenen über diesem Skript (deploy/backup/).
AUFGABEN_DIR="${AUFGABEN_DIR:-$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)}"
if [[ ! -f "$AUFGABEN_DIR/compose.yaml" || ! -f "$AUFGABEN_DIR/.env" ]]; then
  echo "In $AUFGABEN_DIR fehlen compose.yaml oder .env, AUFGABEN_DIR auf das Installationsverzeichnis setzen." >&2
  exit 1
fi

# restic nur mit beiden Angaben. Eine halbe Einrichtung soll auffallen, statt still lokal zu sichern.
if [[ -n "${RESTIC_REPOSITORY:-}" || -n "${RESTIC_PASSWORD:-}" ]]; then
  : "${RESTIC_REPOSITORY:?fehlt in $ENV_FILE}" "${RESTIC_PASSWORD:?fehlt in $ENV_FILE}"
  target=restic
else
  target=lokal
fi

stamp=$(date +%Y%m%d-%H%M%S)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
umask 077

echo "[$(date -Is)] Sicherung startet ($target)"

# Konsistenter Abzug im laufenden Betrieb (pg_dump arbeitet mit einem Snapshot).
dump="$work/aufgaben-$stamp.dump"
docker compose --project-directory "$AUFGABEN_DIR" exec -T db \
  pg_dump -U aufgaben -d aufgaben --format=custom --no-owner > "$dump"
# Ein leerer oder abgeschnittener Abzug ist keine Sicherung: Das Inhaltsverzeichnis muss lesbar sein.
docker compose --project-directory "$AUFGABEN_DIR" exec -T db pg_restore --list < "$dump" > /dev/null

# Konfiguration ohne Klartext-Geheimnisse ist im Repository; .env und secrets/ separat mitsichern.
cp "$AUFGABEN_DIR/.env" "$work/env-$stamp"
cp -r "$AUFGABEN_DIR/secrets" "$work/secrets-$stamp" 2>/dev/null || true
# Eigene TLS-Zertifikate (internes Netz) und die Nginx-Konfiguration gehören zur Wiederherstellung.
# Das restic-Kennwort (/etc/aufgaben-backup.env) bewusst NICHT, es gehört getrennt verwahrt.
cp -r "$AUFGABEN_DIR/tls" "$work/tls-$stamp" 2>/dev/null || true
mkdir -p "$work/nginx-$stamp"
cp /etc/nginx/sites-available/aufgaben* "$work/nginx-$stamp/" 2>/dev/null || true

if [[ "$target" == restic ]]; then
  restic backup --host aufgaben --tag aufgaben "$work"
  restic forget --host aufgaben --tag aufgaben --keep-daily 14 --keep-weekly 8 --keep-monthly 12 --prune
  restic check --read-data-subset=5%
else
  BACKUP_DIR="${BACKUP_DIR:-$AUFGABEN_DIR/backups}"
  BACKUP_KEEP="${BACKUP_KEEP:-14}"
  mkdir -p "$BACKUP_DIR"
  chmod 700 "$BACKUP_DIR"
  archive="$BACKUP_DIR/aufgaben-$stamp.tar.gz"
  tar -C "$work" -czf "$archive" .
  # Die Namen beginnen mit Datum und Uhrzeit, sortiert stehen die ältesten hinten.
  find "$BACKUP_DIR" -maxdepth 1 -name 'aufgaben-*.tar.gz' | sort -r | tail -n +"$((BACKUP_KEEP + 1))" | xargs -r -d '\n' rm -f --
  echo "Lokal gesichert: $archive ($(du -h "$archive" | cut -f1))"
  echo "Hinweis: Die Sicherung liegt auf diesem Server. Für Sicherungen außer Haus restic einrichten (siehe Kopf dieses Skripts)."
fi

echo "[$(date -Is)] Sicherung fertig"
