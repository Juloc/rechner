#!/bin/sh
# install-agent.sh - install (or update, or remove) the Rechner agent(s) on a Linux machine. One installer; up to TWO agents per machine (docs/AGENT.md, "Two agents on a desktop machine").
#
# The script decides by itself what this machine is:
#   desktop  a graphical session and the desktop stack (python3-gi, GTK 3, Wnck) are there: it installs BOTH agents.
#              role host     the system service: its own system user "rechner-agent" (no login shell), a sandboxed systemd service in /opt/rechner-agent. Only it answers the host requests
#                            (system values, updates, disks, services, Docker, confirmed actions) and only it can reach the root helper.
#              role desktop  the agent of YOUR session (autostart entry or systemd user service, never root, never sudo): window bar, program launcher, photo, file and clipboard.
#                            It never answers a host request and never reaches the root helper. Files go to ~/.local/share/rechner (an existing installation is updated where it is).
#            An old single agent (0.7 to 0.13, one agent for both) is switched to the role desktop (its start line gets --role desktop) and the system service is added.
#   host     no desktop (Docker VM, Proxmox host, server): only the system service (role host).
# In every case the same rules apply (details in the documentation):
#   - rechner-agent.py (and for a desktop rechner-clip.py) come from YOUR server only (/agent-files/, SHA-256 checked against /agent-files/SHA256SUMS, signature checked when ssh-keygen is there, no redirects, size limit),
#   - /etc/rechner-agent/permissions is owned by root (the agent cannot change what it may do) and EMPTY unless you name words with --allow. The words belong to the system service only,
#   - the small root helper (rechner-agent-helper.py, from your server, checksum checked) is installed ONLY when a word that needs root is allowed (updates, reboot, services, logs, disks, files-root, processes):
#     a socket-activated systemd service, socket reachable only by the system service's user. The desktop agent never gets sudo or root and never reaches the helper.
# The script talks to the server you name with --server and to nobody else. It never reads or asks for a password; sudo asks for its own.
#
# Usage (as root through sudo from your own account; a desktop needs sudo only for the permission file and the root helper):
#   sh install-agent.sh --server https://os.example.org --code-host ABCDE-FGHIJ --code-desktop KLMNO-PQRST [options]     (the app makes both codes; a machine without a desktop uses only the first)
#   sh install-agent.sh --server https://os.example.org --code ABCDE-FGHIJ [options]                                      (one agent: with --host or --desktop, or on a machine that has only one kind)
#   --code CODE        the one-time code of the single agent this run installs (with two agents in one run use --code-host and --code-desktop)
#   --code-host CODE   the one-time code of the system service (role host)
#   --code-desktop CODE  the one-time code of the session agent (role desktop)
#   --dry-run          only show what would happen (needs no root, changes nothing, downloads nothing)
#   --desktop | --host install only that one agent (default: detect, a desktop machine gets both; an installation that exists already counts)
#   --user NAME        the user whose session runs the desktop agent (default: the user who called sudo); with --host: the service account (default rechner-agent, created when missing)
#   --allow WORDS      write these words to /etc/rechner-agent/permissions, comma separated, from: updates reboot services docker logs disks files-root processes wol wol-any. NEVER a default: without this option the agent can only read.
#                      Every action also needs your confirmation in the app each time and the "Aktionen" level for this host there. updates: install updates, refresh package lists (apt only);
#                      reboot: reboot and power off; services: list/start/stop/restart systemd services; docker: start/stop/restart containers, pull images (needs Docker socket access:
#                      see --docker-group); logs: read bounded logs of services and containers; disks: read the SMART health of the disks (read only, through the root helper);
#                      files-root: EQUALS root. The Files app may list, read, write, rename and delete files on this machine AS ROOT (only with the level "Alles" for this host in the
#                      app; every action and every read is confirmed there and recorded). Whoever can use it can read /etc/shadow and write any file (cron, units, ssh keys), so it
#                      is root itself. The agent's own files and the folders above them stay protected from the Files app, but that is a guard rail, not a limit. Allow it only where you accept that.
#                      processes: end, force-end and re-prioritise a process (through the root helper; never pid 1, the agent itself or a kernel thread);
#                      listing processes needs no word;
#                      wol: send a Wake-on-LAN packet (needs no root helper) for a target you name in /etc/rechner-agent/permissions with a line "wol NAME aa:bb:cc:dd:ee:ff [BROADCAST]"
#                      (at most 4; the caller only picks a name); wol-any: also for any hardware address the caller gives, but only into this machine's own networks.
#                      The words only add; remove one by editing the file as root.
#   --allow-updates    same as --allow updates
#   --docker-group     let the system service read the Docker socket (supplementary group "docker"; that group is root-equivalent, read the docs first). The desktop agent has no part in it
#   --systemd          desktop agent: run it as a systemd user service instead of an autostart entry (kept when it is already one)
#   --allow-http       test only: allow a server address without TLS
#   --no-start         install, but do not start the agent
#   --uninstall        stop and remove the agent(s), their files, configuration and token, the root helper and (service) the user if this script created it. --desktop or --host removes only that one
#   --help
# Re-running is safe and updates an existing installation without a new code: present users, files and units are left alone unless they differ; a token stays. What an earlier
# run set is read back and kept: the words of /etc/rechner-agent/permissions, the service account, the Docker group and --allow-http of the unit. A re-run only ever adds.
# Without systemd the files are installed and the command to start the agent by hand is printed.
# POSIX sh; checked with "shellcheck -s sh".

set -eu
PATH="$PATH:/usr/local/sbin:/usr/sbin:/sbin"      # useradd, nologin and friends live there; a plain user's PATH often lacks it

ETC_DIR=/etc/rechner-agent
UNIT_NAME=rechner-agent.service
UNIT_FILE=/etc/systemd/system/$UNIT_NAME
HOST_APP_DIR=/opt/rechner-agent
HELPER_DIR=/usr/local/libexec/rechner-agent
HELPER_FILE=$HELPER_DIR/rechner-agent-helper.py
HELPER_PYTHON=/usr/bin/python3                    # the root helper runs with the system's own interpreter, in isolated mode (-I): no PYTHON* variable, no folder of the path
HELPER_SOCKET_PATH=/run/rechner-agent-helper.sock
HELPER_SOCKET_UNIT=rechner-agent-helper.socket
HELPER_SERVICE_UNIT=rechner-agent-helper@.service
HELPER_SOCKET_FILE=/etc/systemd/system/$HELPER_SOCKET_UNIT
HELPER_SERVICE_FILE=/etc/systemd/system/$HELPER_SERVICE_UNIT
KNOWN_WORDS="updates reboot services docker logs disks files-root processes wol wol-any"

SERVER="" CODE="" CODE_HOST="" CODE_DESKTOP="" USER_OPT="" ALLOW_WORDS="" DOCKER_GROUP=0 ALLOW_HTTP=0 DRY=0 NO_START=0 UNINSTALL=0 FORCE_MODE="" WANT_SYSTEMD=0
TMPDIRS=""

# created_by_us NAME: this script created the account NAME (it is listed in $ETC_DIR/.created-user, one name per line). Only then it may take over or remove /var/lib/NAME.
created_by_us() { [ -f "$ETC_DIR/.created-user" ] && grep -qxF -- "$1" "$ETC_DIR/.created-user"; }

say() { printf '%s\n' "$*"; }
warn() { printf 'warning: %s\n' "$*" >&2; }
die() { printf 'error: %s\n' "$*" >&2; exit 1; }
have() { command -v "$1" >/dev/null 2>&1; }
plan() { printf '  [would] %s\n' "$*"; }
doing() { printf '  [do]    %s\n' "$*"; }

# shellcheck disable=SC2317  # called through the trap
cleanup() {
  for d in $TMPDIRS; do rm -rf "$d"; done
}
trap cleanup EXIT INT TERM

# act "description" command args...: in a dry run only the description is shown
act() {
  desc=$1; shift
  if [ "$DRY" = 1 ]; then plan "$desc"; return 0; fi
  doing "$desc"
  "$@"
}

usage() { sed -n '2,/^$/p' "$0" | sed '$d' | sed 's/^# \{0,1\}//'; }

while [ $# -gt 0 ]; do
  case "$1" in
    --server) [ $# -ge 2 ] || die "--server needs a value"; SERVER=$2; shift 2 ;;
    --code) [ $# -ge 2 ] || die "--code needs a value"; CODE=$2; shift 2 ;;
    --code-host) [ $# -ge 2 ] || die "--code-host needs a value"; CODE_HOST=$2; shift 2 ;;
    --code-desktop) [ $# -ge 2 ] || die "--code-desktop needs a value"; CODE_DESKTOP=$2; shift 2 ;;
    --user) [ $# -ge 2 ] || die "--user needs a value"; USER_OPT=$2; shift 2 ;;
    --allow) [ $# -ge 2 ] || die "--allow needs a value (for example updates,logs)"; ALLOW_WORDS="$ALLOW_WORDS $(printf '%s' "$2" | tr ',' ' ')"; shift 2 ;;
    --allow-updates) ALLOW_WORDS="$ALLOW_WORDS updates"; shift ;;
    --docker-group) DOCKER_GROUP=1; shift ;;
    --systemd) WANT_SYSTEMD=1; shift ;;
    --allow-http) ALLOW_HTTP=1; shift ;;
    --no-start) NO_START=1; shift ;;
    --dry-run) DRY=1; shift ;;
    --uninstall) UNINSTALL=1; shift ;;
    --desktop) [ "$FORCE_MODE" != host ] || die "--desktop and --host exclude each other"; FORCE_MODE=desktop; shift ;;
    --host) [ "$FORCE_MODE" != desktop ] || die "--desktop and --host exclude each other"; FORCE_MODE=host; shift ;;
    --help|-h) usage; exit 0 ;;
    *) die "unknown option: $1 (see --help)" ;;
  esac
done

if [ -n "$USER_OPT" ]; then
  case "$USER_OPT" in
    *[!A-Za-z0-9._-]*|-*|.*) die "--user: letters, digits, . - and _ only" ;;
  esac
  # The agent never runs as root: not as the service account (it would own its own permission file's folder, the helper socket, /var/lib/root) and not as the desktop user
  [ "$USER_OPT" != root ] || die "--user root: the agent never runs as root (it runs as an account without rights; the root helper does what needs root)"
  [ "$(id -u "$USER_OPT" 2>/dev/null || echo x)" != 0 ] || die "--user $USER_OPT has user id 0, which is root: the agent never runs as root"
fi

# RECHNER_INSTALL_FAKE_ETC / RECHNER_INSTALL_FAKE_UNIT_FILE: tests only, and only in a dry run (nothing is written): another folder for what an earlier run installed
ETC_TRUST=1
if [ "$DRY" = 1 ] && [ -n "${RECHNER_INSTALL_FAKE_ETC:-}" ]; then ETC_DIR=$RECHNER_INSTALL_FAKE_ETC; ETC_TRUST=0; fi
if [ "$DRY" = 1 ] && [ -n "${RECHNER_INSTALL_FAKE_UNIT_FILE:-}" ]; then UNIT_FILE=$RECHNER_INSTALL_FAKE_UNIT_FILE; fi

# ----------------------------------------------------------------------------------------------- the earlier installation (julos-agent)
# This agent used to be the JulOS agent. An installation of that one is moved over: its token and its permission words are carried over (never fewer than before),
# the old service, autostart entry and root helper are stopped and switched off, the old files stay (they are listed at the end so you can delete them).
# RECHNER_INSTALL_FAKE_LEGACY_ETC / _HOST / _DESK: tests only, and only in a dry run: another old /etc folder, "an old host agent is there", "an old desktop agent is there".
LEGACY_ETC=/etc/julos-agent
LEGACY_TRUST=1
if [ "$DRY" = 1 ] && [ -n "${RECHNER_INSTALL_FAKE_LEGACY_ETC:-}" ]; then LEGACY_ETC=$RECHNER_INSTALL_FAKE_LEGACY_ETC; LEGACY_TRUST=0; fi
LEGACY_UNIT=julos-agent.service
LEGACY_UNIT_FILE=/etc/systemd/system/$LEGACY_UNIT
# RECHNER_INSTALL_FAKE_LEGACY_UNIT_FILE: tests only, and only in a dry run: another file for the old unit
if [ "$DRY" = 1 ] && [ -n "${RECHNER_INSTALL_FAKE_LEGACY_UNIT_FILE:-}" ]; then LEGACY_UNIT_FILE=$RECHNER_INSTALL_FAKE_LEGACY_UNIT_FILE; fi
LEGACY_APP=/opt/julos-agent
# RECHNER_INSTALL_FAKE_VARLIB: tests only, and only in a dry run: another /var/lib (the homes of the service accounts)
VARLIB=/var/lib
if [ "$DRY" = 1 ] && [ -n "${RECHNER_INSTALL_FAKE_VARLIB:-}" ]; then VARLIB=$RECHNER_INSTALL_FAKE_VARLIB; fi
LEGACY_HOME=$VARLIB/julos-agent
# legacy_user: the account of the old service (User= of its unit, like host_user does for this one), else julos-agent. A name that is not plain, root, or an account with user id 0 does not count.
legacy_user() {
  u=""
  if [ -f "$LEGACY_UNIT_FILE" ]; then u=$(sed -n 's/^User=//p' "$LEGACY_UNIT_FILE" | head -n 1); fi
  case "$u" in ''|*[!A-Za-z0-9._-]*|-*|.*|root) u="" ;; *) ;; esac
  if [ -n "$u" ] && [ "$(id -u "$u" 2>/dev/null || echo x)" = 0 ]; then u=""; fi
  printf '%s' "${u:-julos-agent}"
}
LEGACY_USER=$(legacy_user)
LEGACY_HELPER_DIR=/usr/local/libexec/julos-agent
LEGACY_HELPER_SOCKET_FILE=/etc/systemd/system/julos-agent-helper.socket
LEGACY_HELPER_SERVICE_FILE=/etc/systemd/system/julos-agent-helper@.service
LEGACY_HOST=0
if [ -e "$LEGACY_UNIT_FILE" ] || [ -d "$LEGACY_APP" ] || [ -d "$LEGACY_HOME/.config/julos" ] || { [ "$DRY" = 1 ] && [ "${RECHNER_INSTALL_FAKE_LEGACY_HOST:-}" = 1 ]; }; then LEGACY_HOST=1; fi

# words_in_file FILE DIR TRUST WHAT: the known words of a permission file on stdout (space separated, each once). Only when root owns the file and its folder and nobody
# else can write them (a file that anyone could have changed is not trusted: then nothing is carried over, which is the safe side); only the first word of a line (a
# "wol NAME MAC" line gives wol, never its name)
words_in_file() {
  f=$1 d=$2 trust=$3 what=$4
  [ -f "$f" ] || return 0
  if [ "$trust" = 1 ]; then
    if [ "$(stat -c %u "$f" 2>/dev/null || echo x)" != 0 ] || [ "$(stat -c %u "$d" 2>/dev/null || echo x)" != 0 ]; then
      warn "$f is not owned by root: its words are NOT carried over ($what)"; return 0
    fi
    for m in "$(stat -c %a "$f")" "$(stat -c %a "$d")"; do
      case "$m" in *[2367]|*[2367]?) warn "$f or its folder can be written by others: its words are NOT carried over ($what)"; return 0 ;; *) ;; esac
    done
  fi
  found=""
  for w in $(sed -e 's/#.*//' -e 's/^[[:space:]]*//' -e 's/[[:space:]].*//' "$f"); do
    case " $KNOWN_WORDS " in *" $w "*) case " $found " in *" $w "*) ;; *) found="$found $w" ;; esac ;; *) ;; esac
  done
  printf '%s' "${found# }"
}
# The words of the old permission file (julos-agent)
LEGACY_WORDS=$(words_in_file "$LEGACY_ETC/permissions" "$LEGACY_ETC" "$LEGACY_TRUST" "set the words again with --allow")
# The words an earlier run of this script left in the permission file: a re-run keeps them (it only ever adds; to take a word away edit the file as root)
INSTALLED_WORDS=$(words_in_file "$ETC_DIR/permissions" "$ETC_DIR" "$ETC_TRUST" "set the words again with --allow")
# The words move over once: when this agent has its own permission file already, the old file is not read again (a re-run would otherwise bring back a word the owner removed)
if [ -f "$ETC_DIR/permissions" ]; then LEGACY_WORDS=""; fi
# MOVED_MARK: written (by root, beside the old file, so an uninstall of this agent keeps it) once the old agent is gone. From then on the old files give nothing any more.
MOVED_MARK=$LEGACY_ETC/.moved-to-rechner
if [ -e "$MOVED_MARK" ]; then LEGACY_WORDS=""; fi
# The lines "wol NAME MAC [BROADCAST]" of the old file are the targets root set: they move with the word wol (only well-formed ones; the same trust check as the words)
LEGACY_WOL=""
case " $LEGACY_WORDS " in *" wol "*) LEGACY_WOL=$(sed -e 's/#.*//' -e 's/^[[:space:]]*//' -e 's/[[:space:]]*$//' "$LEGACY_ETC/permissions" | tr 'A-Z' 'a-z' | grep -E '^wol[[:space:]]+[a-z0-9][a-z0-9_-]{0,31}[[:space:]]+([0-9a-f]{2}:){5}[0-9a-f]{2}([[:space:]]+[0-9]{1,3}(\.[0-9]{1,3}){3})?$' || true) ;; *) ;; esac
# NAMED_WORDS: what this run asks for (--allow, and what is carried over from the old agent): only these need root in a desktop re-run. INSTALLED_WORDS only keeps what is there.
NAMED_WORDS="$ALLOW_WORDS $LEGACY_WORDS"
ALLOW_WORDS="$NAMED_WORDS $INSTALLED_WORDS"

# The allowed words: only known ones, each once
WORDS=""
for w in $ALLOW_WORDS; do
  case " $KNOWN_WORDS " in
    *" $w "*) case " $WORDS " in *" $w "*) ;; *) WORDS="$WORDS $w" ;; esac ;;
    *) die "--allow: unknown word \"$w\" (known: $KNOWN_WORDS)" ;;
  esac
done
WORDS=${WORDS# }
# What an earlier run put in the host unit: a re-run keeps the service account, the Docker group and --allow-http (it only ever adds)
UNIT_DOCKER=0 UNIT_HTTP=0
if [ -f "$UNIT_FILE" ]; then
  grep -Eq '^SupplementaryGroups=docker' "$UNIT_FILE" && UNIT_DOCKER=1
  grep -Eq '^ExecStart=.* --allow-http( |$)' "$UNIT_FILE" && UNIT_HTTP=1
fi
# host_user: the service account: --user, else the one of the installed unit (a user name that is plain and is not root), else the default
host_user() {
  if [ -n "$USER_OPT" ]; then printf '%s' "$USER_OPT"; return 0; fi
  u=""
  if [ -f "$UNIT_FILE" ]; then u=$(sed -n 's/^User=//p' "$UNIT_FILE" | head -n 1); fi
  case "$u" in ''|*[!A-Za-z0-9._-]*|-*|.*|root) u="" ;; *) ;; esac
  if [ -n "$u" ] && [ "$(id -u "$u" 2>/dev/null || echo x)" = 0 ]; then u=""; fi
  printf '%s' "${u:-rechner-agent}"
}
has_word() { case " $WORDS " in *" $1 "*) return 0 ;; *) return 1 ;; esac; }
# What needs root: apt, systemctl, journalctl, reboot, files as root. Docker goes through the socket the agent already reads.
NEED_HELPER=0
for w in updates reboot services logs disks files-root processes; do if has_word "$w"; then NEED_HELPER=1; fi; done

IS_ROOT=0
if [ "$(id -u)" = 0 ]; then IS_ROOT=1; fi

# ----------------------------------------------------------------------------------------------- who is the desktop user, what is this machine
# The user whose session would run a desktop agent: --user, else the one who called sudo, else the plain user running this script. Plain root without sudo has none.
DESK_USER=""
if [ -n "$USER_OPT" ]; then DESK_USER=$USER_OPT
elif [ -n "${SUDO_USER:-}" ] && [ "$SUDO_USER" != root ]; then
  case "$SUDO_USER" in *[!A-Za-z0-9._-]*|-*|.*) ;; *) DESK_USER=$SUDO_USER ;; esac
elif [ "$IS_ROOT" = 0 ]; then DESK_USER=$(id -un)
fi
# RECHNER_INSTALL_FAKE_HOME / RECHNER_INSTALL_FAKE_HOST: tests only, and only in a dry run (where nothing is changed): another home folder, and "a host agent is installed"
user_home() {
  if [ "$DRY" = 1 ] && [ -n "${RECHNER_INSTALL_FAKE_HOME:-}" ]; then printf '%s\n' "$RECHNER_INSTALL_FAKE_HOME"; return 0; fi
  getent passwd "$1" 2>/dev/null | cut -d: -f6
}
user_exists() { id "$1" >/dev/null 2>&1; }

PYTHON=$(command -v python3 || true)

# The desktop stack of the agent (PyGObject, GTK 3, Wnck). RECHNER_INSTALL_FAKE_DESKTOP=1|0 decides without looking (tests only).
desktop_stack() {
  case "${RECHNER_INSTALL_FAKE_DESKTOP:-}" in 1) return 0 ;; 0) return 1 ;; *) ;; esac
  [ -n "$PYTHON" ] || return 1
  "$PYTHON" -c 'import gi; gi.require_version("Gtk", "3.0"); gi.require_version("Wnck", "3.0")' >/dev/null 2>&1
}

# A graphical session of this user (X11 or Wayland, per logind). Without one registered there (a VNC or remote session, no logind), a LOCAL display in the caller's
# environment counts (":0", ":10.0"; sudo keeps DISPLAY); a forwarded one over SSH ("localhost:10.0") does not.
graphical_session() {
  case "${RECHNER_INSTALL_FAKE_DESKTOP:-}" in 1) return 0 ;; 0) return 1 ;; *) ;; esac
  if have loginctl; then
    for sid in $(loginctl list-sessions --no-legend 2>/dev/null | awk -v u="$1" '$3 == u { print $1 }'); do
      case "$(loginctl show-session "$sid" -p Type --value 2>/dev/null)" in x11|wayland|mir) return 0 ;; *) ;; esac
    done
  fi
  case "${DISPLAY:-}" in :*) return 0 ;; *) ;; esac
  [ -n "${WAYLAND_DISPLAY:-}" ]
}

# An installation that exists already decides first: a host agent as a system service, or a desktop agent that is started for this user.
HOST_EXISTS=0
if [ -e "$UNIT_FILE" ] || [ -d "$HOST_APP_DIR" ] || { [ "$DRY" = 1 ] && [ "${RECHNER_INSTALL_FAKE_HOST:-}" = 1 ]; }; then HOST_EXISTS=1; fi
DESK_HOME="" DESK_GROUP=""
if [ -n "$DESK_USER" ] && user_exists "$DESK_USER"; then
  DESK_HOME=$(user_home "$DESK_USER")
  DESK_GROUP=$(id -gn "$DESK_USER")
fi
DESK_CONFIG_DIR=""
if [ -n "$DESK_HOME" ]; then DESK_CONFIG_DIR=$DESK_HOME/.config; fi
# Where an existing desktop agent starts from (autostart entry or user unit), when that folder belongs to the user and is not a git checkout.
existing_desk_dir() {
  [ -n "$DESK_CONFIG_DIR" ] || return 1
  for f in "$DESK_CONFIG_DIR/autostart/rechner-agent.desktop" "$DESK_CONFIG_DIR/systemd/user/rechner-agent.service"; do
    [ -f "$f" ] || continue
    p=$(grep -o '/[^" ]*rechner-agent\.py' "$f" | head -n 1 || true)
    [ -n "$p" ] || continue
    d=${p%/*}
    [ -d "$d" ] || continue
    [ ! -e "$d/.git" ] || continue
    [ "$(stat -c %U "$d" 2>/dev/null || true)" = "$DESK_USER" ] || continue
    printf '%s\n' "$d"
    return 0
  done
  return 1
}
DESK_EXISTS=0
if [ -n "$DESK_CONFIG_DIR" ] && { [ -f "$DESK_CONFIG_DIR/autostart/rechner-agent.desktop" ] || [ -f "$DESK_CONFIG_DIR/systemd/user/rechner-agent.service" ]; }; then DESK_EXISTS=1; fi

# An earlier desktop agent (julos-agent): its autostart entry or user service, and its token
LEGACY_DESK=0
if [ -n "$DESK_CONFIG_DIR" ] && { [ -f "$DESK_CONFIG_DIR/autostart/julos-agent.desktop" ] || [ -f "$DESK_CONFIG_DIR/systemd/user/julos-agent.service" ] || { [ "$DRY" = 1 ] && [ "${RECHNER_INSTALL_FAKE_LEGACY_DESK:-}" = 1 ]; }; }; then LEGACY_DESK=1; fi
if [ "$LEGACY_DESK" = 1 ]; then DESK_EXISTS=1; fi
HOST_ANY=$HOST_EXISTS
if [ "$LEGACY_HOST" = 1 ]; then HOST_ANY=1; fi

# Which agents this run works on: "host" (the system service), "desktop" (the session agent) or "host desktop". --host and --desktop name one; otherwise a desktop machine gets both.
ROLES=$FORCE_MODE
WHY=""
if [ -z "$ROLES" ] && [ "$UNINSTALL" = 0 ]; then
  if [ -z "$DESK_USER" ]; then ROLES=host; WHY="no user to run a desktop agent for (plain root without sudo)"
  elif [ "$DESK_EXISTS" = 1 ]; then ROLES="host desktop"; WHY="a desktop agent is installed for $DESK_USER already (it becomes role desktop and keeps its token; the system service is added or updated)"
  elif desktop_stack && graphical_session "$DESK_USER"; then ROLES="host desktop"; WHY="a graphical session of $DESK_USER and the desktop stack (GTK, Wnck) are there"
  elif graphical_session "$DESK_USER"; then
    if [ "$HOST_ANY" = 1 ]; then ROLES=host; WHY="a host agent is installed here already; the desktop stack (GTK, Wnck) is missing, so there is no session agent (sudo apt install python3-gi gir1.2-gtk-3.0 gir1.2-wnck-3.0, then run again)"
    else die "a graphical session of $DESK_USER was found, but the desktop stack is missing (so this would become a host agent without window bar and clipboard). Install it and run again: sudo apt install python3-gi gir1.2-gtk-3.0 gir1.2-wnck-3.0   (or add --host to install only the system service)"
    fi
  else ROLES=host; WHY="no graphical session of a user was found"
  fi
fi
has_role() { case " $ROLES " in *" $1 "*) return 0 ;; *) return 1 ;; esac; }
one_role() { [ "$ROLES" = host ] || [ "$ROLES" = desktop ]; }
# The service account: with --host the --user of this run, else the account of the installed unit, else rechner-agent (--user otherwise names the person of the session agent)
service_user() { if [ "$FORCE_MODE" = host ]; then host_user; else (USER_OPT=""; host_user); fi; }

SYSTEMD=0
if have systemctl && [ -d /run/systemd/system ]; then SYSTEMD=1; fi
SVC_CONFIG=$VARLIB/$(service_user)/.config/rechner/agent.json

# desk_entries AGENT: the start entries (autostart, user service) of that agent (rechner-agent or julos-agent) of the session user that exist
desk_entries() {
  [ -n "$DESK_CONFIG_DIR" ] || return 0
  for f in "$DESK_CONFIG_DIR/autostart/$1.desktop" "$DESK_CONFIG_DIR/systemd/user/$1.service"; do
    [ ! -f "$f" ] || printf '%s\n' "$f"
  done
}
# A single agent: a start entry without "--role desktop", so it answers the host requests itself. A session agent: one with it.
single_entry() { desk_entries "$1" | while read -r f; do grep -q -- '--role desktop' "$f" || printf '%s\n' "$f"; done; }
session_entry() { { desk_entries rechner-agent; desk_entries julos-agent; } | while read -r f; do ! grep -q -- '--role desktop' "$f" || printf '%s\n' "$f"; done; }
SINGLE_EXISTS=0
if [ -n "$(single_entry rechner-agent)$(single_entry julos-agent)" ]; then SINGLE_EXISTS=1; fi

# Will the system service of this run have a token? A code for it, one that it has, or the one of the old service that moves over.
HOST_TOKEN=0
if [ -n "$CODE_HOST" ] || { [ -n "$CODE" ] && [ "$FORCE_MODE" = host ]; } || [ -f "$SVC_CONFIG" ] || [ -f "$LEGACY_HOME/.config/julos/agent.json" ] ||
  { [ "$DRY" = 1 ] && { [ "${RECHNER_INSTALL_FAKE_HOST:-}" = 1 ] || [ "${RECHNER_INSTALL_FAKE_LEGACY_HOST:-}" = 1 ]; }; } ||
  { [ "$IS_ROOT" = 0 ] && [ "$SYSTEMD" = 1 ] && systemctl is-active --quiet "$UNIT_NAME"; }; then HOST_TOKEN=1; fi
# Without a token the service cannot take over, so the desktop agent stays the only agent and keeps its host functions. (A first installation with a plain --code still
# asks for both codes.)
if [ "$UNINSTALL" = 0 ] && [ -z "$FORCE_MODE" ] && has_role host && has_role desktop && [ "$HOST_TOKEN" = 0 ] && { [ -z "$CODE" ] || [ "$SINGLE_EXISTS" = 1 ]; }; then
  ROLES=desktop
  say "note: no code for the system service: only the desktop agent is set up or updated, and it keeps doing the host functions itself. To add the system service later, run this again with sudo and --code-host CODE (the app makes the code)."
fi

# service_ready: the system service has its token and runs, so it can take over from an older agent (a dry run: it would)
service_ready() {
  if [ "$DRY" = 1 ]; then
    if has_role host; then [ "$HOST_TOKEN" = 1 ] && [ "$NO_START" = 0 ]; else [ "$HOST_TOKEN" = 1 ]; fi
    return
  fi
  [ "$SYSTEMD" = 1 ] && systemctl is-active --quiet "$UNIT_NAME" && { [ "$IS_ROOT" = 0 ] || [ -f "$SVC_CONFIG" ]; }
}
# session_role: "desktop" when a system service answers the host requests, else nothing (one agent for both). A start line that has the role keeps it while a service
# with a token is there (or, without root, when that cannot be read).
session_role() {
  if service_ready; then printf 'desktop'
  elif [ -n "$(session_entry)" ] && { [ "$IS_ROOT" = 0 ] || [ -f "$SVC_CONFIG" ] || [ -e "$LEGACY_UNIT_FILE" ]; }; then printf 'desktop'
  fi
}
SESSION_ROLE=""
# keep_old_desktop: a single julos-agent with words or a root helper is left exactly as it is until a system service can take over (the new single agent would have less)
keep_old_desktop() {
  [ -n "$(single_entry julos-agent)" ] && [ -z "$(session_role)" ] && { [ -n "$LEGACY_WORDS" ] || [ -e "$LEGACY_HELPER_SOCKET_FILE" ]; }
}


# an old service that could read the Docker socket keeps that, and so does the installed unit (the same state as before, nothing more)
if [ "$UNINSTALL" = 0 ] && [ -f "$LEGACY_UNIT_FILE" ] && grep -Eq '^SupplementaryGroups=docker' "$LEGACY_UNIT_FILE"; then DOCKER_GROUP=1; fi
if [ "$UNINSTALL" = 0 ] && [ "$UNIT_DOCKER" = 1 ]; then DOCKER_GROUP=1; fi

# use_role ROLE: the settings of the agent that is worked on now (MODE is its role; the old name stays because every step below reads it)
use_role() {
  MODE=$1
  if [ "$MODE" = desktop ]; then
    [ -n "$DESK_USER" ] || die "--desktop: no user for the agent. Run it with sudo from your own account (the agent runs in your session), or name the user with --user"
    user_exists "$DESK_USER" || die "--desktop: the user \"$DESK_USER\" does not exist"
    RUN_USER=$DESK_USER
    RUN_HOME=$DESK_HOME
    RUN_GROUP=$DESK_GROUP
    APP_DIR=$(existing_desk_dir || true)
    [ -n "$APP_DIR" ] || APP_DIR=$DESK_HOME/.local/share/rechner
    CONFIG_FILE=$DESK_HOME/.config/rechner/agent.json
    ROLE_CODE=$CODE_DESKTOP
  else
    RUN_USER=$(service_user)
    RUN_HOME=$VARLIB/$RUN_USER
    RUN_GROUP=$RUN_USER
    APP_DIR=$HOST_APP_DIR
    CONFIG_FILE=$RUN_HOME/.config/rechner/agent.json
    ROLE_CODE=$CODE_HOST
  fi
  if one_role && [ -z "$ROLE_CODE" ]; then ROLE_CODE=$CODE; fi
}

# check_root_needs: a real run without root. The system service always needs root; a run that would set up both then sets up only the session agent (and says so). The session
# agent needs root only for words this run names (--allow, or carried over from the old agent); words that an earlier run left in the permission file are kept as they are:
# that file and the root helper are not touched (one note line).
check_root_needs() {
  [ "$DRY" = 0 ] && [ "$IS_ROOT" = 0 ] && [ "$UNINSTALL" = 0 ] || return 0
  if [ "$ROLES" != desktop ]; then
    if [ "$FORCE_MODE" = host ] || [ "$ROLES" = host ]; then die "needs root: run it with sudo (or add --dry-run to only look)"; fi
    warn "not root: only the desktop agent is set up. Run it with sudo to add or update the system service as well."
    ROLES=desktop
  fi
  case "$NAMED_WORDS" in
    *[![:space:]]*) die "needs root for --allow (the permission file and the root helper belong to root): run it with sudo (or add --dry-run to only look)" ;;
    *) ;;
  esac
  if [ "$NEED_HELPER" = 1 ] || [ -n "$WORDS" ]; then
    say "note: not root: the words an earlier run set ($WORDS) stay as they are; the permission file and the root helper are left untouched (run it with sudo to change them)"
    NEED_HELPER=0
  fi
  [ "$DESK_USER" = "$(id -un)" ] || die "needs root to set up the agent for another user: run it with sudo (or add --dry-run to only look)"
}
check_root_needs

# ----------------------------------------------------------------------------------------------- run as the agent's user
# as_user command args...: as the agent's user (the desktop user, or the service account), without a shell login
as_user() {
  if [ "$IS_ROOT" = 0 ]; then "$@"
  elif have runuser; then runuser -u "$RUN_USER" -- "$@"
  elif have setpriv; then setpriv --reuid="$RUN_USER" --regid="$RUN_GROUP" --init-groups "$@"
  else
    line=""
    for a in "$@"; do line="$line '$(printf '%s' "$a" | sed "s/'/'\\\\''/g")'"; done
    su -s /bin/sh -c "exec$line" "$RUN_USER"
  fi
}
# own_dir DIR: the folder itself (never its content, never through a link) belongs to the agent's user. Only root changes an owner, and only of a folder that no one
# but root could have replaced (the parents are root's: /opt, /var/lib). What is inside is written by the user itself (as_user), so root never follows the user's links.
own_dir() { if [ "$IS_ROOT" = 1 ]; then chown -h "$RUN_USER":"$RUN_GROUP" "$1"; fi; }
# install_file_as_user SRC DEST: mode 0755, written as the agent's user; install(1) removes an existing name (a link too) and creates a new file
install_file_as_user() { as_user install -m 0755 "$1" "$2"; }

NOLOGIN=/usr/sbin/nologin
for n in /usr/sbin/nologin /sbin/nologin /usr/bin/nologin /bin/false; do
  if [ -x "$n" ]; then NOLOGIN=$n; break; fi
done
# write_moved_mark: once nothing of the old agent is left that could still use its words, and they stand in the new file
write_moved_mark() {
  [ "$DRY" = 0 ] && [ "$IS_ROOT" = 1 ] || return 0
  [ -f "$LEGACY_ETC/permissions" ] && [ -f "$ETC_DIR/permissions" ] && [ ! -e "$MOVED_MARK" ] || return 0
  [ ! -e "$LEGACY_UNIT_FILE" ] && [ ! -e "$LEGACY_HELPER_SOCKET_FILE" ] && [ -z "$(desk_entries julos-agent)" ] || return 0
  : > "$MOVED_MARK"
}

# ----------------------------------------------------------------------------------------------- uninstall
uninstall_root_parts() {   # the root helper, its units and the permission file: shared by both kinds
  write_moved_mark
  if have systemctl && [ -d /run/systemd/system ] && [ -e "$HELPER_SOCKET_FILE" ]; then
    act "stop and disable $HELPER_SOCKET_UNIT" systemctl disable --now "$HELPER_SOCKET_UNIT" || true
  fi
  [ ! -e "$HELPER_SOCKET_FILE" ] || act "remove $HELPER_SOCKET_FILE" rm -f "$HELPER_SOCKET_FILE"
  [ ! -e "$HELPER_SERVICE_FILE" ] || act "remove $HELPER_SERVICE_FILE" rm -f "$HELPER_SERVICE_FILE"
  [ ! -d "$HELPER_DIR" ] || act "remove $HELPER_DIR (the root helper)" rm -rf "$HELPER_DIR"
  if have systemctl && [ -d /run/systemd/system ]; then act "systemctl daemon-reload" systemctl daemon-reload; fi
}

uninstall_host() {
  say "Removing the Rechner host agent."
  if have systemctl && [ -d /run/systemd/system ]; then
    act "stop and disable $UNIT_NAME" systemctl disable --now "$UNIT_NAME" || true
  fi
  [ ! -e "$UNIT_FILE" ] || act "remove $UNIT_FILE" rm -f "$UNIT_FILE"
  uninstall_root_parts
  [ ! -d "$HOST_APP_DIR" ] || act "remove $HOST_APP_DIR" rm -rf "$HOST_APP_DIR"
  # the home /var/lib/NAME and the account only go when this script made the account (an existing account named with --user keeps its folder)
  created=0
  if created_by_us "$RUN_USER"; then created=1; fi
  [ ! -d "$ETC_DIR" ] || act "remove $ETC_DIR" rm -rf "$ETC_DIR"
  if [ -d "$RUN_HOME" ]; then
    if [ "$created" = 1 ]; then act "remove $RUN_HOME (log and the stored token)" rm -rf "$RUN_HOME"
    else
      say "  $RUN_HOME stays: the account $RUN_USER was not created by this script; only the agent's own token and log go (as $RUN_USER)"
      act "remove $RUN_HOME/.config/rechner and $RUN_HOME/.local/state/rechner (the stored token and the log)" as_user rm -rf "$RUN_HOME/.config/rechner" "$RUN_HOME/.local/state/rechner"
    fi
  fi
  if [ "$created" = 1 ] && id "$RUN_USER" >/dev/null 2>&1; then
    if have userdel; then act "remove the user $RUN_USER (created by this script)" userdel "$RUN_USER"
    elif have deluser; then act "remove the user $RUN_USER (created by this script)" deluser "$RUN_USER"
    fi
  fi
  say "Done. Also remove the agent in the app (host dialog, \"Agent entfernen\") so the token is dead on the server too."
}

uninstall_desktop() {
  say "Removing the Rechner desktop agent of $DESK_USER."
  agent_py=$APP_DIR/rechner-agent.py
  if [ -f "$agent_py" ] && [ -n "$PYTHON" ]; then
    act "stop the agent and remove its autostart entry or user service, files, configuration, token and log (rechner-agent.py uninstall)" as_user env -u XDG_CONFIG_HOME -u XDG_STATE_HOME HOME="$DESK_HOME" "$PYTHON" "$agent_py" uninstall --yes
  else
    for f in "$DESK_CONFIG_DIR/autostart/rechner-agent.desktop" "$DESK_CONFIG_DIR/autostart/rechner-clip.desktop"; do
      [ ! -e "$f" ] || act "remove $f" as_user rm -f "$f"
    done
  fi
  say "The folder $DESK_HOME/julos-uploads (photos and files for the clipboard) stays."
  if [ "$HOST_EXISTS" = 1 ]; then
    say "The system service stays, with its root helper and $ETC_DIR (remove it with --host --uninstall)."
  elif [ "$IS_ROOT" = 1 ]; then
    uninstall_root_parts
    [ ! -d "$ETC_DIR" ] || act "remove $ETC_DIR" rm -rf "$ETC_DIR"
  elif [ -e "$HELPER_SOCKET_FILE" ] || [ -d "$ETC_DIR" ]; then
    say "Run it with sudo as well to remove the root helper and $ETC_DIR."
  fi
  say "Done. Also remove the agent in the app (host dialog, \"Agent entfernen\") so the token is dead on the server too."
}

if [ "$UNINSTALL" = 1 ]; then
  # Without --desktop or --host: whatever is installed here (both, if both are); nothing installed: the host cleanup, which is harmless
  did=0
  if [ "$FORCE_MODE" = desktop ] || { [ -z "$FORCE_MODE" ] && [ "$DESK_EXISTS" = 1 ]; }; then
    if [ -z "$DESK_USER" ] || [ -z "$DESK_HOME" ]; then die "--uninstall: no desktop user (run it with sudo from your own account, or name the user with --user)"; fi
    if [ "$DRY" = 0 ] && [ "$IS_ROOT" = 0 ] && [ "$DESK_USER" != "$(id -un)" ]; then die "needs root: run it with sudo (or add --dry-run to only look)"; fi
    APP_DIR=$(existing_desk_dir || true)
    [ -n "$APP_DIR" ] || APP_DIR=$DESK_HOME/.local/share/rechner
    RUN_USER=$DESK_USER RUN_GROUP=$DESK_GROUP RUN_HOME=$DESK_HOME
    uninstall_desktop
    did=1
  fi
  if [ "$FORCE_MODE" = host ] || { [ -z "$FORCE_MODE" ] && { [ "$HOST_EXISTS" = 1 ] || [ "$did" = 0 ]; }; }; then
    if [ "$DRY" = 0 ] && [ "$IS_ROOT" = 0 ]; then die "needs root: run it with sudo (or add --dry-run to only look)"; fi
    RUN_USER=$(service_user)
    RUN_GROUP=$RUN_USER RUN_HOME=$VARLIB/$RUN_USER
    uninstall_host
  fi
  exit 0
fi

# ----------------------------------------------------------------------------------------------- checks
if [ -z "$SERVER" ] && [ "$ROLES" = desktop ]; then
  here=$(cd "$(dirname "$0")" && pwd)
  [ -f "$here/rechner-agent.py" ] || die "--server is required (the address of your server, for example https://os.example.org)"
  LOCAL_SRC=$here          # no server: a desktop on the same machine as the server uses the files next to this script (the local socket way)
else
  LOCAL_SRC=""
  [ -n "$SERVER" ] || die "--server is required (the address of your server, for example https://os.example.org)"
fi
SERVER=${SERVER%/}
if [ -n "$SERVER" ]; then
  case "$SERVER" in
    https://*) ;;
    http://localhost|http://localhost:*|http://127.0.0.1|http://127.0.0.1:*) ;;
    http://*) [ "$ALLOW_HTTP" = 1 ] || die "a server address without TLS (http) is refused: the token would travel in the clear. Test only: --allow-http" ;;
    *) die "--server must start with https://" ;;
  esac
  case "$SERVER" in
    *[!A-Za-z0-9._:/-]*) die "--server contains characters that do not belong in a server address" ;;
  esac
fi
for c in "$CODE" "$CODE_HOST" "$CODE_DESKTOP"; do
  [ -z "$c" ] || [ -n "$SERVER" ] || die "a code needs --server"
  [ -z "$c" ] || printf '%s' "$c" | grep -Eq '^[A-Za-z2-7]{5}-?[A-Za-z2-7]{5}$' || die "--code, --code-host, --code-desktop: expected the one-time code from the app, like ABCDE-FGHIJ"
done
if [ -n "$CODE" ] && ! one_role; then die "this run installs two agents (system service and session agent): give --code-host and --code-desktop (the command of the app has both), or add --host or --desktop to install only one"; fi
if [ -n "$CODE_HOST" ] && ! has_role host; then say "note: --code-host is not used (no system service in this run)"; fi
if [ -n "$CODE_DESKTOP" ] && ! has_role desktop; then say "note: --code-desktop is not used (no session agent in this run)"; fi
if [ -n "$WORDS" ] && ! has_role host && [ -n "$(session_role)" ]; then warn "--allow is not used: the permission words belong to the system service only (run without --desktop, or with --host)"; fi

if [ -z "$PYTHON" ]; then
  if [ "$DRY" = 1 ]; then warn "python3 is missing (install it first: apt install python3)"; else die "python3 is missing: apt install python3 (3.9 or newer)"; fi
  PYTHON=/usr/bin/python3
elif ! "$PYTHON" -c 'import sys; sys.exit(0 if sys.version_info >= (3, 9) else 1)'; then
  die "python3 is older than 3.9 (the process actions need pidfd: Python 3.9 and kernel 5.3)"
fi
FETCH=""
if have curl; then FETCH=curl; elif have wget; then FETCH=wget; fi
if [ -z "$FETCH" ] && [ -n "$SERVER" ]; then
  if [ "$DRY" = 1 ]; then warn "neither curl nor wget found"; else die "neither curl nor wget found (apt install curl)"; fi
fi
if has_role desktop && ! desktop_stack; then
  msg="the desktop stack is missing: sudo apt install python3-gi gir1.2-gtk-3.0 gir1.2-wnck-3.0"
  if [ "$DRY" = 1 ]; then warn "$msg"; else die "$msg"; fi
fi

if has_role host && [ "$DOCKER_GROUP" = 1 ] && [ "$SYSTEMD" = 1 ] && ! getent group docker >/dev/null 2>&1; then
  if [ "$DRY" = 1 ]; then warn "--docker-group: no group \"docker\" on this machine"; else die "--docker-group: no group \"docker\" on this machine"; fi
fi
if [ "$ROLES" = host ] && [ -z "$FORCE_MODE" ] && [ -n "$USER_OPT" ]; then say "note: --user names the person of the session agent; to name the account of the system service add --host"; fi
if has_role host && has_role desktop; then say "Two agents (${WHY:-both given}): the system service (role host) and the session agent of $DESK_USER (role desktop)."; fi
if [ -n "$WORDS" ] && has_role host; then say "Actions you allow on this machine (each one still needs your confirmation in the app): $WORDS"; elif has_role host; then say "No action words: the agent can only read (add --allow to change that, see --help)."; fi
if has_word docker && [ "$DOCKER_GROUP" = 0 ] && has_role host; then warn "docker is allowed, but the agent has no access to the Docker socket yet (--docker-group, or give it a socket proxy that allows start/stop; see docs/AGENT.md)"; fi
[ "$DRY" = 0 ] || say "Dry run: nothing is changed."

# ----------------------------------------------------------------------------------------------- helpers
sha256_of() {
  if have sha256sum; then sha256sum "$1" | cut -d' ' -f1
  elif have shasum; then shasum -a 256 "$1" | cut -d' ' -f1
  elif have openssl; then openssl dgst -sha256 "$1" | sed 's/^.*= //'
  else die "no sha256sum, shasum or openssl to check the download"
  fi
}

# Only from the server named with --server, no redirects, bounded size (curl stops at the limit; wget has no such option, so the size is checked after the download)
MAX_DOWNLOAD=2097152
fetch() {  # url dest
  case "$FETCH" in
    curl) curl -fsS --max-redirs 0 --max-filesize "$MAX_DOWNLOAD" --connect-timeout 15 --max-time 60 -o "$2" "$1" ;;
    wget)
      wget -q --max-redirect=0 --timeout=30 -O "$2" "$1" || return 1
      if [ "$(wc -c < "$2")" -gt "$MAX_DOWNLOAD" ]; then rm -f "$2"; warn "the download of $1 is larger than $MAX_DOWNLOAD bytes: refused"; return 1; fi ;;
  esac
}

# >>> signature check
# The same public keys as UPDATE_KEYS in rechner-agent.py, one per line. The check protects a download made with a script you already trust: on a first install this script comes from
# your server too, so there the server is still trusted.
UPDATE_KEYS="ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIGuiPPSwDHuBW01kiJcJIQ7qDV+Il3JEWF7fPNlwxx0D"
SIGNATURE_KEYGEN="/usr/bin/ssh-keygen /usr/local/bin/ssh-keygen"
# check_signature NAME DIR: DIR/NAME against NAME.sig from the server. A signature that does not fit ends the run; without ssh-keygen, or from a server built without signatures, it
# says so and goes on.
check_signature() {
  keygen=""
  for k in $SIGNATURE_KEYGEN; do if [ -x "$k" ]; then keygen=$k; break; fi; done
  if [ -z "$keygen" ]; then warn "no ssh-keygen: the signature of $1 is not checked (apt install openssh-client)"; return 0; fi
  if ! fetch "$SERVER/agent-files/$1.sig" "$2/$1.sig" 2>/dev/null; then warn "the server has no signature for $1: not checked"; return 0; fi
  printf '%s\n' "$UPDATE_KEYS" | sed 's/^/release /' > "$2/allowed_signers"
  limit=""; if have timeout; then limit="timeout 20"; fi
  if said=$($limit "$keygen" -Y verify -f "$2/allowed_signers" -I release -n "julos-agent-update:$1" -s "$2/$1.sig" < "$2/$1" 2>&1); then say "  signature ok: $1"; return 0; fi
  case "$said" in *"unknown option"*|*"illegal option"*) warn "this ssh-keygen cannot check signatures (OpenSSH 8.1 or newer): $1 is not checked"; return 0 ;; esac
  die "the signature of $1 does not fit: nothing installed"
}
# <<< signature check

# fetch_checked NAME DIR: NAME from /agent-files/ into DIR, compared with SHA256SUMS and checked as Python; prints the checksum
SUMS_DIR=""
fetch_checked() {
  name=$1; dest=$2
  if [ -z "$SUMS_DIR" ]; then
    SUMS_DIR=$(mktemp -d); TMPDIRS="$TMPDIRS $SUMS_DIR"
    fetch "$SERVER/agent-files/SHA256SUMS" "$SUMS_DIR/SHA256SUMS" || die "download of SHA256SUMS failed (is $SERVER the address of your server?)"
  fi
  fetch "$SERVER/agent-files/$name" "$dest/$name" || die "download of $name failed (is $SERVER the address of your server, and is it new enough?)"
  want=$(awk -v n="$name" '$2 == n || $2 == "*" n { print $1 }' "$SUMS_DIR/SHA256SUMS" | head -n 1)
  [ -n "$want" ] || die "SHA256SUMS does not list $name"
  got=$(sha256_of "$dest/$name")
  [ "$want" = "$got" ] || die "checksum mismatch for $name (server says $want, download is $got): nothing installed"
  check_signature "$name" "$dest"
  "$PYTHON" -c 'import sys; compile(open(sys.argv[1], "rb").read(), sys.argv[2], "exec")' "$dest/$name" "$name" || die "the download of $name is not valid Python"
  say "  checksum ok: $name $got"
}

install_user() {
  if [ "$MODE" = desktop ]; then
    say "  the agent runs as the existing user $RUN_USER"
    return 0
  fi
  if id "$RUN_USER" >/dev/null 2>&1; then
    say "  user $RUN_USER exists"
    return 0
  fi
  if have useradd; then act "create the system user $RUN_USER (no login shell)" useradd --system --user-group --home-dir "$RUN_HOME" --create-home --shell "$NOLOGIN" "$RUN_USER"
  elif have adduser; then act "create the system user $RUN_USER (no login shell)" adduser -S -D -h "$RUN_HOME" -s "$NOLOGIN" "$RUN_USER"
  elif [ "$DRY" = 1 ]; then warn "neither useradd nor adduser found"
  else die "neither useradd nor adduser found"
  fi
  if [ "$DRY" = 0 ]; then mkdir -p "$ETC_DIR"; printf '%s\n' "$RUN_USER" >> "$ETC_DIR/.created-user"; fi
}

# The agent's files. Host: /opt/rechner-agent, owned by the service account (the agent replaces its own file on an update). Desktop: owned by the user, same reason.
# rechner-clip.py (photos and files for the clipboard) belongs to the desktop only.
install_files() {
  files="rechner-agent.py"
  [ "$MODE" = desktop ] && files="rechner-agent.py rechner-clip.py"
  if [ "$MODE" = desktop ]; then
    act "create $APP_DIR (owned by $RUN_USER: the agent replaces its own file when you update it in the app)" as_user mkdir -p "$APP_DIR"
    act "create the state and upload folders of $RUN_USER (log, ~/julos-uploads)" as_user mkdir -p "$RUN_HOME/julos-uploads" "$RUN_HOME/.local/state/rechner"
  else
    # /var/lib/NAME is the agent's home. Its owner is only set (and its mode) when it is new or when this script made the account; a folder that belongs to someone else stays as it is
    HOME_OURS=0
    if [ ! -e "$RUN_HOME" ] || created_by_us "$RUN_USER"; then HOME_OURS=1
    elif [ "$(stat -c %U "$RUN_HOME" 2>/dev/null || echo x)" != "$RUN_USER" ]; then
      msg="$RUN_HOME exists and is not owned by $RUN_USER, and this script did not create that account: it does not change the owner of a folder it did not make. Fix it by hand or name another --user"
      if [ "$DRY" = 1 ]; then warn "$msg"; else die "$msg"; fi
    fi
    act "create $APP_DIR (owned by $RUN_USER: the agent replaces its own file when you update it in the app)" mkdir -p "$APP_DIR"
    act "create $RUN_HOME (token, log; only $RUN_USER)" mkdir -p "$RUN_HOME"
  fi
  if [ "$DRY" = 1 ]; then
    if [ -n "$LOCAL_SRC" ]; then
      plan "copy $files from $LOCAL_SRC (no server named: the files next to this script) to $APP_DIR"
    else
      plan "download $SERVER/agent-files/rechner-agent.py and $SERVER/agent-files/SHA256SUMS, compare the SHA-256, install as $APP_DIR/rechner-agent.py"
      [ "$MODE" = desktop ] && plan "download $SERVER/agent-files/rechner-clip.py the same way (the clipboard helper)"
    fi
    return 0
  fi
  tmp=$(mktemp -d); TMPDIRS="$TMPDIRS $tmp"
  if [ -n "$LOCAL_SRC" ]; then
    for f in $files; do [ -f "$LOCAL_SRC/$f" ] || continue; cp "$LOCAL_SRC/$f" "$tmp/$f"; done
  else
    doing "download $files and SHA256SUMS from $SERVER"
    for f in $files; do fetch_checked "$f" "$tmp"; done
  fi
  # The files are checked here, as root, in a folder only root can change; they are then put in place AS THE AGENT'S USER (install_file_as_user), so a link that the user
  # planted in $APP_DIR is replaced and never followed by root, and root never changes the owner of a name in a folder the user controls.
  chmod 0755 "$tmp"
  [ "$MODE" = desktop ] || own_dir "$APP_DIR"          # the host's folders have root's parents; a desktop folder is made by the user itself (as_user mkdir above)
  for f in $files; do
    [ -f "$tmp/$f" ] || continue
    chmod 0644 "$tmp/$f"
    got=$(sha256_of "$tmp/$f")
    if [ -f "$APP_DIR/$f" ] && [ ! -L "$APP_DIR/$f" ] && [ "$(sha256_of "$APP_DIR/$f")" = "$got" ]; then
      say "  $APP_DIR/$f is already this version"
    else
      install_file_as_user "$tmp/$f" "$APP_DIR/$f"
    fi
  done
  if [ "$MODE" = desktop ]; then
    as_user chmod 0700 "$RUN_HOME/.local/state/rechner" 2>/dev/null || true
  else
    if [ "$HOME_OURS" = 1 ]; then own_dir "$RUN_HOME"; chmod 0750 "$RUN_HOME"; fi
  fi
}

# ensure_final_newline FILE: a word appended to a file whose last line has no newline would stick to that line ("wol x aa:..:ff" + "updates")
ensure_final_newline() {
  if [ -s "$1" ] && [ -n "$(tail -c 1 "$1")" ]; then printf '\n' >> "$1"; fi
}

install_permissions() {
  if [ "$IS_ROOT" = 0 ] && [ "$DRY" = 0 ]; then
    say "  not root: $ETC_DIR/permissions is left as it is (without that file the agent can only read); run it with sudo to set words"
    return 0
  fi
  if [ "$DRY" = 1 ]; then
    if [ -n "$WORDS" ]; then
      plan "create $ETC_DIR/permissions (root-owned, 0644) and add the words: $WORDS"
    else
      plan "create $ETC_DIR/permissions (root-owned, 0644) with no word: the agent can only read"
    fi
    [ -z "$LEGACY_WOL" ] || plan "add the wake targets of the old agent: $(printf '%s\n' "$LEGACY_WOL" | awk '{ printf "%s ", $2 }')"
    return 0
  fi
  doing "configure $ETC_DIR/permissions (owned by root: the agent cannot give itself rights)"
  mkdir -p "$ETC_DIR"
  chmod 0755 "$ETC_DIR"
  if [ ! -f "$ETC_DIR/permissions" ]; then
    cat > "$ETC_DIR/permissions" <<'PERMS'
# What this agent may do on this machine, one word per line (the server must also allow it, and every single action needs your confirmation in the app).
# Reading (system values, update list, failed services, containers) needs no entry. By default NOTHING below is set: the agent can only read.
# Words (remove a line to take the right away; the agent and its root helper read this file again at every request):
#   updates    install updates, refresh package lists, repair half configured packages (apt)
#   reboot     reboot and power off
#   services   list, start, stop, restart systemd services
#   docker     start, stop, restart containers, pull images (also needs access to the Docker socket)
#   logs       read bounded logs of services and containers
#   disks      read the SMART health of the disks (read only, through the root helper)
#   files-root EQUALS root: the Files app may list, read, write, rename and delete any file as ROOT (needs the level "Alles" for this host in the app)
#   processes  end, force-end and re-prioritise a process (through the root helper; never pid 1, the agent itself or a kernel thread)
#   wol        send Wake-on-LAN packets for the targets named in lines "wol NAME aa:bb:cc:dd:ee:ff [BROADCAST]" below (at most 4; the caller only picks a name)
#   wol-any    also for any hardware address the caller gives, but only into this machine's own networks (the caller never names an address)
PERMS
  fi
  chown root:root "$ETC_DIR/permissions" 2>/dev/null || true
  chmod 0644 "$ETC_DIR/permissions"
  ensure_final_newline "$ETC_DIR/permissions"
  for w in $WORDS; do
    if ! grep -Eq "^[[:space:]]*${w}([[:space:]#].*)?\$" "$ETC_DIR/permissions"; then printf '%s\n' "$w" >> "$ETC_DIR/permissions"; fi
  done
  add_wol_lines "$ETC_DIR/permissions"
}

# add_wol_lines FILE: the target lines of the old agent that have no line of the same name yet
add_wol_lines() {
  [ -n "$LEGACY_WOL" ] || return 0
  printf '%s\n' "$LEGACY_WOL" | while read -r w name rest; do
    if ! grep -Eiq "^[[:space:]]*wol[[:space:]]+${name}[[:space:]]" "$1"; then printf '%s\n' "$w $name${rest:+ $rest}" >> "$1"; fi
  done
}

# Who may talk to the root helper: the system service's account and nobody else (its own group, mode 0660). The session agent has no part in it; a socket that an older
# installation made for the desktop user is made the service's again here.
helper_socket_unit_text() {
  if [ "${MODE:-host}" = desktop ]; then s_user=$RUN_USER s_mode=0600; else s_user=root s_mode=0660; fi      # desktop: a single agent without a system service
  cat <<UNIT
[Unit]
Description=Rechner agent helper (root side of confirmed actions)

[Socket]
ListenStream=$HELPER_SOCKET_PATH
SocketUser=$s_user
SocketGroup=$RUN_GROUP
SocketMode=$s_mode
Accept=yes
MaxConnections=4

[Install]
WantedBy=sockets.target
UNIT
}

# The numeric user id of the agent's account: the helper only answers this user (SO_PEERCRED), the socket's rights are the first bar and this is the second
agent_uid() { id -u "$RUN_USER" 2>/dev/null || true; }

helper_service_unit_text() {
  uid=$(agent_uid)
  [ -n "$uid" ] || uid="<the user id of $RUN_USER>"      # only in a dry run: the account is made before the real run gets here
  cat <<UNIT
[Unit]
Description=Rechner agent helper (one confirmed action, as root)

[Service]
Type=simple
ExecStart=$HELPER_PYTHON -I $HELPER_FILE --agent-uid $uid
StandardInput=socket
StandardOutput=socket
StandardError=journal
TimeoutStopSec=30
# No ProtectKernelModules here: installing a kernel package writes /lib/modules, and that is a confirmed action of the word updates
LockPersonality=yes
UNIT
  # The sandbox would hide /home and give the helper its own /tmp. For files as root that would be a lie (the Files app would show an empty /home and a private /tmp),
  # so with files-root the helper sees the real file system; without that word the stricter view stays.
  if ! has_word files-root; then printf 'ProtectHome=yes\nPrivateTmp=yes\n'; fi
}

# The root helper for actions that need root: installed when such a word was named with --allow, or when it is there already (a re-run updates it). It belongs to the
# system service; without one, to the single desktop agent. prepare_helper downloads and checks it (so a failure happens before anything is changed), install_helper
# puts it in place.
helper_of_the_service() { [ -e "$HELPER_SOCKET_FILE" ] && grep -q '^SocketUser=root$' "$HELPER_SOCKET_FILE"; }
helper_of_a_person() { [ -e "$HELPER_SOCKET_FILE" ] && ! grep -q '^SocketUser=root$' "$HELPER_SOCKET_FILE"; }
wants_helper() {
  [ "$NEED_HELPER" = 1 ] || [ -e "$HELPER_SOCKET_FILE" ] || return 1
  [ "$SYSTEMD" = 1 ] || return 1
  [ "$MODE" = host ] || ! helper_of_the_service
}
HELPER_TMP=""
prepare_helper() {
  HELPER_TMP=""
  if [ "$NEED_HELPER" = 1 ] && [ "$SYSTEMD" = 0 ]; then
    warn "no systemd on this machine: the root helper is not installed, so actions that need root (updates, reboot, services, logs, disks, files-root, processes) will not work"
  fi
  wants_helper && [ "$DRY" = 0 ] || return 0
  [ -x "$HELPER_PYTHON" ] || die "$HELPER_PYTHON is missing: the root helper runs with the system's python3 only (apt install python3)"
  HELPER_TMP=$(mktemp -d); TMPDIRS="$TMPDIRS $HELPER_TMP"
  if [ -n "$LOCAL_SRC" ]; then
    [ -f "$LOCAL_SRC/rechner-agent-helper.py" ] || die "rechner-agent-helper.py is not next to this script"
    cp "$LOCAL_SRC/rechner-agent-helper.py" "$HELPER_TMP/rechner-agent-helper.py"
  else
    doing "download rechner-agent-helper.py and SHA256SUMS from $SERVER"
    fetch_checked rechner-agent-helper.py "$HELPER_TMP"
  fi
}
install_helper() {
  wants_helper || return 0
  if [ "$DRY" = 1 ]; then
    if [ -n "$LOCAL_SRC" ]; then plan "copy rechner-agent-helper.py from $LOCAL_SRC, install as $HELPER_FILE (root-owned, the agent cannot change it)"
    else plan "download $SERVER/agent-files/rechner-agent-helper.py, compare the SHA-256 with SHA256SUMS, install as $HELPER_FILE (root-owned, the agent cannot change it)"; fi
    plan "write $HELPER_SOCKET_FILE (socket $HELPER_SOCKET_PATH, only $RUN_USER can reach it) and $HELPER_SERVICE_FILE (runs the helper as root, one request per connection):"
    helper_socket_unit_text | grep -v '^$' | sed 's/^/        | /'
    helper_service_unit_text | grep -v '^$' | sed 's/^/        | /'
    plan "systemctl daemon-reload; enable and start $HELPER_SOCKET_UNIT"
    return 0
  fi
  case "$(agent_uid)" in ''|0|*[!0-9]*) die "cannot find the user id of $RUN_USER (the root helper only answers that user)" ;; *) ;; esac
  doing "install the helper as $HELPER_FILE (root-owned)"
  mkdir -p "$HELPER_DIR"
  chown root:root "$HELPER_DIR" 2>/dev/null || true
  chmod 0755 "$HELPER_DIR"
  install -m 0755 "$HELPER_TMP/rechner-agent-helper.py" "$HELPER_FILE"
  chown root:root "$HELPER_FILE" 2>/dev/null || true
  helper_socket_unit_text | grep -v '^$' > "$HELPER_SOCKET_FILE"; chmod 0644 "$HELPER_SOCKET_FILE"
  helper_service_unit_text | grep -v '^$' > "$HELPER_SERVICE_FILE"; chmod 0644 "$HELPER_SERVICE_FILE"
  systemctl daemon-reload
  systemctl enable "$HELPER_SOCKET_UNIT" >/dev/null 2>&1 || true
  systemctl restart "$HELPER_SOCKET_UNIT"
}

# Enrolment: with a code; without one an existing token is kept (updating needs no new code)
enrol() {
  [ -n "$SERVER" ] || return 0
  have_config=0
  if [ -f "$CONFIG_FILE" ]; then have_config=1; fi
  if [ -z "$ROLE_CODE" ]; then
    if [ "$have_config" = 1 ]; then say "  already enrolled (no code given, token kept)"; else warn "no code given for the $MODE agent and not enrolled yet: it will not connect until you enrol (see docs/AGENT.md)"; fi
    return 0
  fi
  if [ "$DRY" = 1 ]; then plan "enrol this machine with the one-time code (as $RUN_USER)"; return 0; fi
  doing "enrol with the one-time code"
  if [ "$MODE" = desktop ]; then flag="--desktop${SESSION_ROLE:+ --role $SESSION_ROLE}"; else flag="--role host"; fi
  http=""
  if [ "$ALLOW_HTTP" = 1 ]; then http=--allow-http; fi
  # shellcheck disable=SC2086  # $flag and $http are fixed words
  # the one-time code goes in through stdin, never as an argument: a command line is readable by every user (ps, /proc)
  printf '%s\n' "$ROLE_CODE" | as_user env -u XDG_CONFIG_HOME -u XDG_STATE_HOME HOME="$RUN_HOME" "$PYTHON" "$APP_DIR/rechner-agent.py" $flag $http --server "$SERVER" --code-stdin && return 0
  if [ "$have_config" = 1 ]; then warn "enrolling failed (code used up or expired?); the earlier token is kept"; return 0; fi
  die "enrolling failed: the code is valid 10 minutes and works once; create a new one in the app"
}

# ----------------------------------------------------------------------------------------------- host: the systemd service
unit_text() {
  groups=""
  if [ "$DOCKER_GROUP" = 1 ]; then groups="SupplementaryGroups=docker"; fi
  flags=""
  if [ "$ALLOW_HTTP" = 1 ] || [ "$UNIT_HTTP" = 1 ]; then flags=" --allow-http"; fi        # this run's flag, or the one the installed unit had (the server address check stays this run's)
  cat <<UNIT
[Unit]
Description=Rechner system service (role host: reports system values and updates to your server)
After=network-online.target
Wants=network-online.target

[Service]
Type=simple
User=$RUN_USER
Group=$RUN_GROUP
$groups
ExecStart=$PYTHON $APP_DIR/rechner-agent.py --role host$flags
Restart=on-failure
RestartSec=10
# exit 2: not enrolled, exit 3: prerequisites missing; trying again would not help
RestartPreventExitStatus=2 3
NoNewPrivileges=yes
ProtectSystem=strict
ProtectHome=read-only
ReadWritePaths=$RUN_HOME $APP_DIR
PrivateTmp=yes
ProtectKernelModules=yes
ProtectKernelLogs=yes
ProtectControlGroups=yes
RestrictSUIDSGID=yes
RestrictRealtime=yes
LockPersonality=yes
RestrictAddressFamilies=AF_UNIX AF_INET AF_INET6 AF_NETLINK
CapabilityBoundingSet=

[Install]
WantedBy=multi-user.target
UNIT
}

install_service() {
  if [ "$SYSTEMD" = 0 ]; then
    warn "no systemd on this machine: the service is not installed. Start the agent by hand (or from your init system) as $RUN_USER:"
    say "    su -s /bin/sh $RUN_USER -c 'HOME=$RUN_HOME $PYTHON $APP_DIR/rechner-agent.py --role host'"
    return 0
  fi
  if [ "$DRY" = 1 ]; then
    plan "write $UNIT_FILE:"
    unit_text | grep -v '^$' | sed 's/^/        | /'
    plan "systemctl daemon-reload; enable and start $UNIT_NAME"
    return 0
  fi
  doing "write $UNIT_FILE"
  new=$(mktemp); TMPDIRS="$TMPDIRS $new"
  unit_text | grep -v '^$' > "$new"
  if [ -f "$UNIT_FILE" ] && cmp -s "$new" "$UNIT_FILE"; then say "  unit unchanged"; else cp "$new" "$UNIT_FILE"; chmod 0644 "$UNIT_FILE"; fi
  systemctl daemon-reload
  if [ "$NO_START" = 1 ]; then
    systemctl enable "$UNIT_NAME" >/dev/null 2>&1 || true
    say "  installed, not started (--no-start). Start: systemctl start $UNIT_NAME"
    return 0
  fi
  if [ ! -f "$CONFIG_FILE" ]; then
    systemctl enable "$UNIT_NAME" >/dev/null 2>&1 || true
    warn "not enrolled: the service is enabled but not started. Enrol with a new code from the app, then: systemctl start $UNIT_NAME"
    return 0
  fi
  doing "enable and (re)start $UNIT_NAME"
  systemctl enable "$UNIT_NAME" >/dev/null 2>&1 || true
  systemctl restart "$UNIT_NAME" || warn "the service did not start (journalctl -u $UNIT_NAME)"
  sleep 2
  systemctl --no-pager --lines=0 status "$UNIT_NAME" || true
}

# ----------------------------------------------------------------------------------------------- desktop: autostart or user service, start in the session
autostart_text() {   # name (rechner-agent or rechner-clip)
  extra=""
  [ "$1" != rechner-agent ] || extra=" --desktop${SESSION_ROLE:+ --role $SESSION_ROLE}"
  cat <<DESKTOP
[Desktop Entry]
Type=Application
Name=Rechner ${1#rechner-}
Exec=$PYTHON "$APP_DIR/$1.py"$extra
X-GNOME-Autostart-enabled=true
NoDisplay=true
DESKTOP
}

user_unit_text() {
  escaped=$(printf '%s' "$APP_DIR/rechner-agent.py" | sed 's/%/%%/g')
  cat <<UNIT
[Unit]
Description=Rechner agent (window bar, program launcher, clipboard, system values and actions)
After=graphical-session.target

[Service]
# Without a graphical session (DISPLAY missing) the agent ends with a clear message in the log and is tried again later
ExecStart=$PYTHON "$escaped" --desktop${SESSION_ROLE:+ --role $SESSION_ROLE}
Restart=on-failure
RestartSec=30

[Install]
WantedBy=default.target
UNIT
}

# systemctl --user for the user (the user manager is reached through its runtime directory when root does it)
user_systemctl() {
  uid=$(id -u "$RUN_USER")
  as_user env XDG_RUNTIME_DIR="/run/user/$uid" DBUS_SESSION_BUS_ADDRESS="unix:path=/run/user/$uid/bus" systemctl --user "$@"
}

# write_user_file DEST (content on stdin): written AS THE USER, never by root. The content goes to a temp file of root's (readable), the user copies it to a new
# temp file in the target folder and renames that over DEST (a rename replaces a link, never follows it). Root never opens a name in the user's folder.
write_user_file() {
  dest=$1
  as_user mkdir -p "$(dirname "$dest")"
  t=$(mktemp)
  cat > "$t"; chmod 0644 "$t"
  if as_user test ! -L "$dest" && as_user cmp -s "$t" "$dest" 2>/dev/null; then say "  $dest unchanged"; rm -f "$t"; return 0; fi
  # shellcheck disable=SC2016  # the single-quoted script is run by the user's own sh: $1 and $2 are meant to expand there
  as_user sh -c 'tmp=$(mktemp "$2.XXXXXX") || exit 1; if cat "$1" > "$tmp" && chmod 0644 "$tmp" && mv -f "$tmp" "$2"; then exit 0; fi; rm -f "$tmp"; exit 1' sh "$t" "$dest" || { rm -f "$t"; return 1; }
  rm -f "$t"
}

# agent_pids FILE...: the processes of the agent's user that run one of these files
agent_pids() {
  for file in "$@"; do
    { ps -eo pid,user:32,args 2>/dev/null || ps -eo pid,user,args; } | awk -v u="$RUN_USER" -v n="python3 $file" '$2 == u && index($0, n) { print $1 }'
  done
}
stop_old_agent() {
  as_user env -u XDG_CONFIG_HOME -u XDG_STATE_HOME HOME="$RUN_HOME" "$PYTHON" "$APP_DIR/rechner-agent.py" stop >/dev/null 2>&1 || true
  # older installations without a pid file, and the clipboard helper, by the exact path of this installation
  for p in $(agent_pids "$APP_DIR/rechner-agent.py" "$APP_DIR/rechner-clip.py"); do kill "$p" 2>/dev/null || true; done
}
# can_start_desktop: a desktop agent can be started in this run (a display, or a user service whose manager is reachable)
can_start_desktop() {
  [ "$NO_START" = 0 ] || return 1
  if display_for_start >/dev/null; then return 0; fi
  [ "$SYSTEMD" = 1 ] && { [ "$WANT_SYSTEMD" = 1 ] || [ -f "$DESK_CONFIG_DIR/systemd/user/rechner-agent.service" ]; } && [ -S "/run/user/$(id -u "$DESK_USER")/bus" ]
}
# new_agent_runs: after install_desktop_start, the new desktop agent is really running
new_agent_runs() {
  [ "$DRY" = 0 ] || return 0
  if [ "$use_unit" = 1 ]; then user_systemctl is-active --quiet rechner-agent.service; return; fi
  [ -n "$(agent_pids "$APP_DIR/rechner-agent.py")" ]
}
# ends_old_julos: the old julos-agent answers the host requests itself while the new system service does too: it is ended even when the new session agent cannot start now
ends_old_julos() { [ -n "$(single_entry julos-agent)" ] && [ "$(session_role)" = desktop ]; }
# julos_waits: otherwise the old julos-agent only goes once the new one runs. When it cannot be started from here, nothing of the desktop agent is changed.
julos_waits() { [ "$LEGACY_DESK" = 1 ] && ! ends_old_julos && ! can_start_desktop; }

install_desktop_start() {
  use_unit=$WANT_SYSTEMD
  if [ -n "$DESK_CONFIG_DIR" ] && [ -f "$DESK_CONFIG_DIR/systemd/user/rechner-agent.service" ]; then use_unit=1; fi     # an existing user service stays one
  unit_path=$DESK_CONFIG_DIR/systemd/user/rechner-agent.service
  auto_path=$DESK_CONFIG_DIR/autostart
  if [ "$use_unit" = 1 ] && [ "$SYSTEMD" = 0 ]; then
    if [ "$DRY" = 1 ]; then warn "--systemd: no systemd on this machine, an autostart entry would be used"; else warn "--systemd: no systemd on this machine, using an autostart entry"; fi
    use_unit=0
  fi
  was_single=0
  if [ -n "$(single_entry rechner-agent)" ] && [ "$SESSION_ROLE" = desktop ]; then was_single=1; fi
  if [ "$DRY" = 1 ]; then
    plan "write $auto_path/rechner-clip.desktop (starts the clipboard helper at login)"
    if [ "$use_unit" = 1 ]; then
      plan "write $unit_path (systemd user service), remove the autostart entry of the agent; enable and start it:"
      user_unit_text | grep -v '^$' | sed 's/^/        | /'
    else
      plan "write $auto_path/rechner-agent.desktop (starts the agent in the session at login: python3 $APP_DIR/rechner-agent.py --desktop${SESSION_ROLE:+ --role $SESSION_ROLE})"
    fi
    [ "$NO_START" = 1 ] || plan "stop an old agent of $RUN_USER, then start the new one in the current session (it also starts at the next login)"
    return 0
  fi
  if [ "$NO_START" = 0 ] && { [ "$use_unit" = 1 ] || display_for_start >/dev/null; }; then
    doing "stop a running old agent of $RUN_USER (it is replaced)"
    stop_old_agent
  elif [ "$was_single" = 1 ]; then
    doing "end the running agent of $RUN_USER: the system service answers the host requests now"
    [ "$use_unit" = 0 ] || user_systemctl stop rechner-agent.service 2>/dev/null || true
    stop_old_agent
    say "  $RUN_USER has no window bar and clipboard until the next login"
  else
    say "  a running agent of $RUN_USER is not stopped (it cannot be started again from here): the new one starts at the next login"
  fi
  doing "write the autostart entries / user service of $RUN_USER"
  autostart_text rechner-clip | write_user_file "$auto_path/rechner-clip.desktop"
  if [ "$use_unit" = 1 ]; then
    as_user rm -f "$auto_path/rechner-agent.desktop"               # do not start twice (as the user: root never touches a name in the user's folder)
    user_unit_text | write_user_file "$unit_path"
    user_systemctl daemon-reload || warn "the user service manager of $RUN_USER is not reachable from here (not logged in?): the unit is written and starts at the next login"
    if [ "$NO_START" = 1 ]; then user_systemctl enable rechner-agent.service || true
    else user_systemctl enable --now rechner-agent.service || warn "could not start the user service now: it starts at the next login"; fi
  else
    autostart_text rechner-agent | write_user_file "$auto_path/rechner-agent.desktop"
    if [ -f "$unit_path" ]; then
      user_systemctl disable --now rechner-agent.service 2>/dev/null || true; as_user rm -f "$unit_path"; user_systemctl daemon-reload 2>/dev/null || true
    fi
  fi
  if [ "$NO_START" = 1 ]; then say "  set up, nothing started (--no-start). Start: python3 $APP_DIR/rechner-agent.py --desktop${SESSION_ROLE:+ --role $SESSION_ROLE}"; return 0; fi
  sleep 1
  [ "$use_unit" = 1 ] || start_in_session
  start_clip_helper
  sleep 2
  as_user env -u XDG_CONFIG_HOME -u XDG_STATE_HOME HOME="$RUN_HOME" "$PYTHON" "$APP_DIR/rechner-agent.py" status || true
}

# remove_new_desktop_start: take back the start entries of a new agent that did not run, so that only the old one starts at the next login
remove_new_desktop_start() {
  if [ -f "$DESK_CONFIG_DIR/systemd/user/rechner-agent.service" ]; then
    user_systemctl disable --now rechner-agent.service 2>/dev/null || true
  fi
  as_user rm -f "$DESK_CONFIG_DIR/systemd/user/rechner-agent.service" "$DESK_CONFIG_DIR/autostart/rechner-agent.desktop" "$DESK_CONFIG_DIR/autostart/rechner-clip.desktop"
  user_systemctl daemon-reload 2>/dev/null || true
}

# The agent has to start inside the graphical session: it needs DISPLAY. sudo usually keeps DISPLAY and XAUTHORITY; without them it starts at the next login.
display_for_start() {
  if [ -n "${DISPLAY:-}" ]; then printf '%s\n' "$DISPLAY"; return 0; fi
  return 1
}
start_in_session() {
  if ! disp=$(display_for_start); then
    say "  no display here (a terminal over SSH?): the agent starts at the next login of $RUN_USER in the graphical session"
    return 0
  fi
  doing "start the agent in the session $disp"
  xa=${XAUTHORITY:-$RUN_HOME/.Xauthority}
  # shellcheck disable=SC2016  # the single-quoted script is run by the user's own sh: $HOME and "$@" are meant to expand there
  as_user env -u XDG_CONFIG_HOME -u XDG_STATE_HOME HOME="$RUN_HOME" DISPLAY="$disp" XAUTHORITY="$xa" sh -c 'cd "$HOME" && (setsid nohup "$@" >/dev/null 2>&1 </dev/null &)' sh "$PYTHON" "$APP_DIR/rechner-agent.py" --desktop ${SESSION_ROLE:+--role "$SESSION_ROLE"}
}
start_clip_helper() {
  [ -f "$APP_DIR/rechner-clip.py" ] || return 0
  disp=$(display_for_start) || return 0
  # shellcheck disable=SC2016  # as above
  as_user env -u XDG_CONFIG_HOME -u XDG_STATE_HOME HOME="$RUN_HOME" DISPLAY="$disp" XAUTHORITY="${XAUTHORITY:-$RUN_HOME/.Xauthority}" sh -c 'cd "$HOME" && (setsid nohup "$@" >"$HOME/.local/state/rechner/clip.log" 2>&1 </dev/null &)' sh "$PYTHON" "$APP_DIR/rechner-clip.py"
}

# ----------------------------------------------------------------------------------------------- move over from julos-agent
migrate_legacy_host() {
  [ "$LEGACY_HOST" = 1 ] || return 0
  # moved over already (the old unit is gone, this agent has its token): nothing to do
  if [ -f "$CONFIG_FILE" ] && [ ! -e "$LEGACY_UNIT_FILE" ]; then return 0; fi
  say "An earlier installation (julos-agent) was found: its token and words move to $RUN_USER. It keeps running until the new service runs."
  if [ -n "$LEGACY_WORDS" ]; then say "  words carried over from $LEGACY_ETC/permissions: $LEGACY_WORDS"; fi
  old_token=$LEGACY_HOME/.config/julos/agent.json
  if [ -f "$CONFIG_FILE" ]; then say "  $CONFIG_FILE exists already: the token there is kept"
  elif [ -f "$old_token" ]; then
    act "copy the token $old_token to $CONFIG_FILE (mode 0600, owner $RUN_USER)" migrate_token "$old_token" "$CONFIG_FILE"
  else say "  no token of the old agent found: enrol with a new code"; fi
}
# retire_legacy_host: only after the new service runs with its token
retire_legacy_host() {
  [ "$LEGACY_HOST" = 1 ] || return 0
  if [ -e "$LEGACY_UNIT_FILE" ]; then
    if [ "$SYSTEMD" = 1 ]; then act "stop and disable $LEGACY_UNIT" systemctl disable --now "$LEGACY_UNIT" || true; fi
    act "remove $LEGACY_UNIT_FILE" rm -f "$LEGACY_UNIT_FILE"
    if [ "$SYSTEMD" = 1 ]; then act "systemctl daemon-reload" systemctl daemon-reload; fi
  elif [ -e "$MOVED_MARK" ]; then return 0
  fi
  add_note "Left behind, delete when you are happy: $LEGACY_ETC $LEGACY_APP $LEGACY_HOME and the user $LEGACY_USER (userdel $LEGACY_USER)."
}
# The old root helper goes once the system service runs and no single julos-agent is left that uses it
remove_legacy_helper() {
  [ -e "$LEGACY_HELPER_SOCKET_FILE" ] || [ -e "$LEGACY_HELPER_SERVICE_FILE" ] || [ -d "$LEGACY_HELPER_DIR" ] || return 0
  if [ "$DRY" = 0 ] && [ -n "$(single_entry julos-agent)" ]; then return 0; fi
  if [ -z "$DESK_USER" ] && [ -e "$LEGACY_HELPER_SOCKET_FILE" ] && ! grep -q '^SocketUser=root$' "$LEGACY_HELPER_SOCKET_FILE"; then
    warn "the old root helper belongs to a person's desktop agent and stays: run this again with sudo from that account"; return 0
  fi
  if [ "$SYSTEMD" = 1 ]; then act "stop and disable julos-agent-helper.socket" systemctl disable --now julos-agent-helper.socket || true; fi
  [ ! -e "$LEGACY_HELPER_SOCKET_FILE" ] || act "remove $LEGACY_HELPER_SOCKET_FILE" rm -f "$LEGACY_HELPER_SOCKET_FILE"
  [ ! -e "$LEGACY_HELPER_SERVICE_FILE" ] || act "remove $LEGACY_HELPER_SERVICE_FILE" rm -f "$LEGACY_HELPER_SERVICE_FILE"
  [ ! -d "$LEGACY_HELPER_DIR" ] || act "remove $LEGACY_HELPER_DIR (the old root helper)" rm -rf "$LEGACY_HELPER_DIR"
  if [ "$SYSTEMD" = 1 ]; then act "systemctl daemon-reload" systemctl daemon-reload; fi
}
# warn_single_agents HOMES: without a session user (plain root) a single desktop agent cannot be switched; say which one
warn_single_agents() {
  for f in "$1"/*/.config/autostart/rechner-agent.desktop "$1"/*/.config/autostart/julos-agent.desktop "$1"/*/.config/systemd/user/rechner-agent.service "$1"/*/.config/systemd/user/julos-agent.service; do
    [ -f "$f" ] || continue
    grep -q -- '--role desktop' "$f" || warn "a desktop agent that still answers the host requests is set up in $f: two agents would answer. Run this installer again with sudo from that person's account."
  done
}
# The wake targets an app set (wol-targets.json) belong to the system service: they move from the old service, or from a single desktop agent of the session user, once
migrate_wol_targets() {
  dest=$RUN_HOME/.local/state/rechner/wol-targets.json
  [ ! -e "$dest" ] || return 0
  src="$LEGACY_HOME/.local/state/julos/wol-targets.json"; owner=$LEGACY_USER
  if [ -e "$MOVED_MARK" ]; then src=""; fi                  # the old files give nothing any more once the move is done
  if [ ! -f "$src" ] && [ -n "$DESK_HOME" ]; then
    owner=$DESK_USER
    src=$DESK_HOME/.local/state/rechner/wol-targets.json    # what a single agent holds now comes before what the old one left
    if [ ! -f "$src" ] && [ ! -e "$MOVED_MARK" ]; then src=$DESK_HOME/.local/state/julos/wol-targets.json; fi
  fi
  [ -f "$src" ] || return 0
  act "copy the wake targets $src to $dest (mode 0600, owner $RUN_USER)" migrate_token "$src" "$dest" "$owner"
}
# legacy_read FILE OWNER: the content of FILE on stdout, only when FILE is a regular file (no link, no link in its path) that the account OWNER owns. Root reads it (the old
# token is private to the old account); nothing else of root's touches the new place. Exit 3: refused.
legacy_read() {
  "$PYTHON" -I -c '
import os, pwd, stat, sys
src, owner = sys.argv[1], sys.argv[2]
try:
    uid = pwd.getpwnam(owner).pw_uid
    if os.path.realpath(src) != src:
        sys.exit(3)
    fd = os.open(src, os.O_RDONLY | os.O_NOFOLLOW | os.O_CLOEXEC)
    st = os.fstat(fd)
    if not stat.S_ISREG(st.st_mode) or st.st_uid != uid or st.st_size > 65536:
        sys.exit(3)
    sys.stdout.buffer.write(os.read(fd, 65536))
except (KeyError, OSError):
    sys.exit(3)
' "$1" "$2"
}
# migrate_token SOURCE DEST [OWNER, default the old account]: a private file of an old account becomes a private file of the agent's user. It is written AS THAT USER (root never creates, chowns or
# follows anything in the new place), from a source that is checked first (legacy_read).
migrate_token() {
  as_user mkdir -p "$(dirname "$2")"
  # a refused source gives an empty stream (a pipe has no exit status of its first part in POSIX sh), so an empty result is the refusal
  # shellcheck disable=SC2016  # the single-quoted script is run by the user's own sh
  legacy_read "$1" "${3:-$LEGACY_USER}" 2>/dev/null | as_user sh -c 'umask 077; cat > "$1"' sh "$2" || true
  if ! as_user test -s "$2"; then
    warn "$1 is not a plain file of ${3:-$LEGACY_USER}: it is NOT copied (a token: enrol with a new code)"
    as_user rm -f "$2"
    return 0
  fi
  as_user chmod 0600 "$2"
}
migrate_legacy_desktop() {
  [ "$LEGACY_DESK" = 1 ] || return 0
  say "An earlier desktop agent (julos-agent) of $RUN_USER was found: its token moves over; the old autostart entry and user service are switched off once the new agent is set up."
  old_token=$DESK_HOME/.config/julos/agent.json
  if [ -f "$CONFIG_FILE" ]; then say "  $CONFIG_FILE exists already: the token there is kept"
  elif [ -f "$old_token" ]; then act "copy the token $old_token to $CONFIG_FILE (mode 0600)" desk_migrate_token "$old_token" "$CONFIG_FILE"
  else say "  no token of the old agent found: enrol with a new code"; fi
}
# retire_legacy_desktop: only after the new agent has a token and its start entry. A running old agent is stopped only when the new one is started now.
retire_legacy_desktop() {
  [ "$LEGACY_DESK" = 1 ] || return 0
  if [ "$DRY" = 0 ] && [ ! -f "$CONFIG_FILE" ]; then
    warn "the new desktop agent is not enrolled: the old julos-agent stays as it is. Run this again with a code."; return 0
  fi
  old_py=""
  for f in $(desk_entries julos-agent); do
    [ -n "$old_py" ] || old_py=$(grep -o '/[^" ]*julos-agent\.py' "$f" | head -n 1 || true)
  done
  [ -n "$old_py" ] || old_py=$DESK_HOME/.local/share/julos/julos-agent.py
  # the wake targets an app set on the old agent move with it (a system service added later takes them from here)
  old_wol=$DESK_HOME/.local/state/julos/wol-targets.json
  new_wol=$DESK_HOME/.local/state/rechner/wol-targets.json
  if [ -f "$old_wol" ] && [ ! -e "$new_wol" ]; then act "copy the wake targets $old_wol to $new_wol (mode 0600)" migrate_token "$old_wol" "$new_wol" "$RUN_USER"; fi
  if [ -f "$old_py" ]; then act "stop the old agent ($old_py stop)" as_user env -u XDG_CONFIG_HOME -u XDG_STATE_HOME HOME="$DESK_HOME" "$PYTHON" "$old_py" stop || true; fi
  if [ "$DRY" = 0 ]; then
    for p in $(agent_pids "$old_py" "${old_py%/*}/julos-clip.py"); do kill "$p" 2>/dev/null || true; done
  fi
  if ! can_start_desktop; then say "  $RUN_USER has no window bar and clipboard until the next login"; fi
  if [ -f "$DESK_CONFIG_DIR/systemd/user/julos-agent.service" ]; then
    if [ "$DRY" = 1 ]; then plan "disable the old user service julos-agent.service and remove its unit"
    else user_systemctl disable --now julos-agent.service 2>/dev/null || true; as_user rm -f "$DESK_CONFIG_DIR/systemd/user/julos-agent.service"; user_systemctl daemon-reload 2>/dev/null || true; fi
  fi
  for f in "$DESK_CONFIG_DIR/autostart/julos-agent.desktop" "$DESK_CONFIG_DIR/autostart/julos-clip.desktop"; do
    [ ! -e "$f" ] || act "remove $f" as_user rm -f "$f"
  done
  add_note "Left behind, delete when you are happy: $DESK_HOME/.local/share/julos and $DESK_HOME/.config/julos. The folder $DESK_HOME/julos-uploads is still used."
}
desk_migrate_token() {   # all as the user; the old token must be a regular file (no link) of this user
  as_user test -f "$1" && as_user test ! -L "$1" && [ "$(as_user stat -c %U "$1")" = "$RUN_USER" ] || { warn "the old token $1 is not a plain file of $RUN_USER: it is NOT copied (enrol with a new code)"; return 0; }
  as_user mkdir -p "$(dirname "$2")"
  as_user sh -c 'umask 077; cp "$1" "$2"' sh "$1" "$2"
  as_user chmod 0600 "$2"
}
MIGRATED_NOTE=""
add_note() { MIGRATED_NOTE="$MIGRATED_NOTE${MIGRATED_NOTE:+ }$1"; }

# ----------------------------------------------------------------------------------------------- go
# The system service first, then the session agent. Nothing of an older agent is stopped or removed before the new one is enrolled and runs.
DESK_KEPT=0
for role in host desktop; do
  has_role "$role" || continue
  if [ "$role" = desktop ] && keep_old_desktop; then
    DESK_KEPT=1
    say "The julos-agent of $DESK_USER stays exactly as it is: it can do things a new single agent could not. To move it, run this again with sudo and --code-host CODE."
    continue
  fi
  if [ "$role" = desktop ] && julos_waits; then
    DESK_KEPT=1
    say "The new desktop agent cannot be started from here (no display): the julos-agent of $DESK_USER stays as it is, running and enabled. Run this again in a terminal of the desktop session to move it."
    continue
  fi
  use_role "$role"
  if [ "$MODE" = host ]; then
    say "Rechner system service (role host): server $SERVER, service account $RUN_USER, files in $APP_DIR"
    say "  it runs as the service account $RUN_USER, sandboxed."
    install_user
    install_files
    migrate_legacy_host
    migrate_wol_targets
    install_permissions
    prepare_helper
    enrol
    install_service
    if service_ready; then
      install_helper
      retire_legacy_host
      # a single desktop agent beside the new service becomes its session agent in this run
      if ! has_role desktop && [ "$SINGLE_EXISTS" = 1 ] && [ -n "$DESK_USER" ]; then ROLES="host desktop"; fi
      if [ -z "$DESK_USER" ] && [ "$IS_ROOT" = 1 ]; then warn_single_agents /home; fi
    else
      # an agent that still works keeps what it has: its helper, and it stays the one that starts
      if [ "$SINGLE_EXISTS" = 0 ] && ! has_role desktop && ! helper_of_a_person; then install_helper; fi
      if [ -e "$LEGACY_UNIT_FILE" ]; then
        if [ "$DRY" = 0 ] && [ "$SYSTEMD" = 1 ]; then systemctl disable --now "$UNIT_NAME" >/dev/null 2>&1 || true; fi
        warn "the new service does not run: the old julos-agent stays as it is. Run this again (with a new code if needed) to finish the move."
      fi
    fi
  else
    SESSION_ROLE=$(session_role)
    if [ -n "$SESSION_ROLE" ]; then
      say "Rechner session agent (role desktop) for $DESK_USER: server ${SERVER:-(none, local socket)}, files in $APP_DIR"
      say "  it runs in the session of $DESK_USER, not as root; it never answers host requests and never reaches the root helper."
    else
      say "Rechner desktop agent for $DESK_USER: server ${SERVER:-(none, local socket)}, files in $APP_DIR"
      say "  it is the only agent here: it runs in the session of $DESK_USER, not as root, and also does the host functions."
    fi
    install_user
    install_files
    migrate_legacy_desktop
    if [ -z "$SESSION_ROLE" ]; then
      if [ "$IS_ROOT" = 1 ] || [ "$DRY" = 1 ]; then
        install_permissions
        prepare_helper
      fi
    fi
    enrol
    if [ -z "$SESSION_ROLE" ] && { [ "$IS_ROOT" = 1 ] || [ "$DRY" = 1 ]; }; then install_helper; fi
    if [ "$LEGACY_DESK" = 1 ] && [ "$DRY" = 0 ] && [ ! -f "$CONFIG_FILE" ]; then retire_legacy_desktop
    elif [ "$LEGACY_DESK" = 1 ] && ! ends_old_julos; then
      install_desktop_start
      if new_agent_runs; then retire_legacy_desktop
      else
        remove_new_desktop_start
        DESK_KEPT=1
        warn "the new desktop agent does not run: the julos-agent of $DESK_USER stays as it is, running and enabled. Run this again to move it."
        [ -z "$ROLE_CODE" ] || warn "the one-time code was used already: if the old agent is signed out, create a new code in the app"
      fi
    else
      install_desktop_start
      retire_legacy_desktop
    fi
  fi
done
if has_role host && service_ready; then remove_legacy_helper; fi
write_moved_mark

if [ -n "$MIGRATED_NOTE" ]; then say "$MIGRATED_NOTE"; fi
if [ "$DRY" = 1 ]; then
  say "Dry run finished. Run it again without --dry-run (with sudo) to install."
else
  if has_role desktop && [ "$DESK_KEPT" = 0 ]; then
    say "Done. The desktop agent: log $DESK_HOME/.local/state/rechner/agent.log   state: python3 $APP_DIR/rechner-agent.py status"
  fi
  if has_role host; then
    say "Done. The system service: log journalctl -u $UNIT_NAME"
  fi
  say "They should show up as connected in the app within a few seconds. Remove: sudo sh install-agent.sh --uninstall"
fi
