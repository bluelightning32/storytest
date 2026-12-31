#!/bin/bash
# Runs the unit test suite, forwarding any extra arguments (e.g., --filter ...)
# to `dotnet test`. Supports --max-tier <N> (or --max-tier=<N>) to skip tests
# requiring a higher StoryTest tier via STORYTEST_MAX_TIER. Works both normally
# and inside sandboxes with a read-only $HOME.

# Exit immediately if a command fails (-e), if an unset variable is referenced (-u),
# or if any command in a pipeline fails (-o pipefail).
set -euo pipefail

# Make unmatched globs expand to an empty list instead of keeping the literal
# pattern (safe script-wide since all other globs here are quoted or `case`
# patterns).
shopt -s nullglob

# Resolve the repository root directory containing this script as an absolute path.
# Unlike `readlink -f`, `cd && pwd` keeps the logical path (preserving symlinks
# rather than resolving them to their physical targets) and works on macOS too.
ROOT="$(cd "$(dirname "$0")" && pwd)"

usage() {
  cat <<EOF
Usage: $(basename "$0") [options] [dotnet-test-args...]

Runs the unit test suite via \`dotnet test\`, forwarding any extra arguments
(such as --filter or --no-build) directly to \`dotnet test\`. Defaults to
\`--logger:"console;verbosity=normal"\` (suppressing stack traces on skipped
tests) unless you pass your own \`-l\` or \`--logger\` argument, such as
\`--logger:"console;verbosity=detailed"\`. Works both normally and inside
sandboxes with a read-only \$HOME.

Options:
  --max-tier <N>, --max-tier=<N>
      Set STORYTEST_MAX_TIER=<N> for the test run so StoryTest tests requiring
      a higher tier (for example, --max-tier 2 skips Tiers 3-5) exit before
      booting Vintage Story and are reported as Skipped.
  -h, --help
      Show this help message and exit.

Environment variables:
  VINTAGE_STORY       Required path to the Vintage Story install directory.
  STORYTEST_MAX_TIER  Optional integer tier limit (overridden by --max-tier).

Run \`dotnet test --help\` for the full list of forwarded dotnet test options.
EOF
}

# Parse StoryTest-specific flags before checking .slnx or VINTAGE_STORY so
# --help works anywhere.
DOTNET_ARGS=()
HAS_LOGGER=false
while [ "$#" -gt 0 ]; do
  case "$1" in
    -h|--help)
      usage
      exit 0
      ;;
    --max-tier)
      if [ "$#" -lt 2 ]; then
        echo "Error: --max-tier requires an integer argument (e.g., --max-tier 2)." >&2
        exit 1
      fi
      MAX_TIER="$2"
      shift 2
      if [[ ! "$MAX_TIER" =~ ^-?[0-9]+$ ]]; then
        echo "Error: --max-tier expects an integer (got '$MAX_TIER')." >&2
        exit 1
      fi
      DOTNET_ARGS+=("-e" "STORYTEST_MAX_TIER=$MAX_TIER")
      ;;
    --max-tier=*)
      MAX_TIER="${1#--max-tier=}"
      shift
      if [[ ! "$MAX_TIER" =~ ^-?[0-9]+$ ]]; then
        echo "Error: --max-tier expects an integer (got '$MAX_TIER')." >&2
        exit 1
      fi
      DOTNET_ARGS+=("-e" "STORYTEST_MAX_TIER=$MAX_TIER")
      ;;
    -l|--logger|-l:*|-l=*|--logger:*|--logger=*)
      HAS_LOGGER=true
      DOTNET_ARGS+=("$1")
      shift
      ;;
    --)
      DOTNET_ARGS+=("$@")
      break
      ;;
    *)
      DOTNET_ARGS+=("$1")
      shift
      ;;
  esac
done

# Default to normal console verbosity (skips stack traces on skipped tests)
# unless the caller passed their own -l / --logger argument. Prepend so it
# stays before any `-- <RunSettings...>` separator or `@response.rsp` file.
# `${DOTNET_ARGS[@]+"${DOTNET_ARGS[@]}"}` expands to nothing when the array
# is empty and preserves per-argument quoting when non-empty; this avoids an
# unbound-variable error under `set -u` on Bash < 4.4 (e.g., macOS Bash 3.2).
if [ "$HAS_LOGGER" = false ]; then
  DOTNET_ARGS=("--logger:console;verbosity=normal" ${DOTNET_ARGS[@]+"${DOTNET_ARGS[@]}"})
fi

# Find the single .slnx solution file in the repository root so this script can
# be reused across different mod repositories without hardcoding the filename.
SLNX_FILES=("$ROOT"/*.slnx)
if [ "${#SLNX_FILES[@]}" -ne 1 ]; then
  echo "Error: expected exactly one .slnx file in $ROOT, found ${#SLNX_FILES[@]}." >&2
  exit 1
fi
SLNX="${SLNX_FILES[0]}"

# Verify that VINTAGE_STORY points to a readable Vintage Story install directory
# before invoking dotnet (avoids hundreds of missing-assembly compiler errors).
if [ -z "${VINTAGE_STORY:-}" ] || [ ! -f "$VINTAGE_STORY/VintagestoryLib.dll" ]; then
  echo "Error: VINTAGE_STORY must point to the Vintage Story install directory containing VintagestoryLib.dll (currently '${VINTAGE_STORY:-}')." >&2
  echo "See readme.md for setup instructions (or grant read access to it if running in a sandbox)." >&2
  exit 1
fi

# Extract every `<Project Path="..." />` from the .slnx file and verify each
# project exists on disk (catches uninitialized git submodules like storytest).
PROJECT_PATHS=()
while IFS= read -r proj_path; do
  PROJECT_PATHS+=("$proj_path")
  if [ ! -f "$ROOT/$proj_path" ]; then
    echo "Error: missing project '$proj_path' referenced by $(basename "$SLNX")." >&2
    echo "If it is a git submodule, run: git submodule update --init --recursive (see readme.md)." >&2
    exit 1
  fi
done < <(sed -n 's/.*<Project[[:space:]]\+Path="\([^"]*\)".*/\1/p' "$SLNX")

# On Linux, .NET 10's `dotnet test` creates a private per-run artifacts
# directory under /run/user/<uid> (which requires a systemd-logind session).
# In sandboxes, containers, or CI agents where that directory is missing or
# unwritable, `dotnet test` leaves VSTEST_ARTIFACTS_DIRECTORY unset and
# `vstest.console` emits a misleading warning blaming an outdated
# Microsoft.NET.Test.Sdk package. Fall back to a directory inside the
# gitignored obj/ folder (avoiding /tmp) unless the caller already set
# VSTEST_ARTIFACTS_BASE_DIRECTORY.
if [ -z "${VSTEST_ARTIFACTS_BASE_DIRECTORY:-}" ] &&
   [ "$(uname -s)" = "Linux" ] &&
   { [ ! -d "/run/user/$(id -u)" ] || [ ! -w "/run/user/$(id -u)" ]; }; then
  mkdir -p -m 700 "$ROOT/obj/vstest-artifacts"
  export VSTEST_ARTIFACTS_BASE_DIRECTORY="$ROOT/obj/vstest-artifacts"
fi

if [ ! -w "$HOME" ]; then
  # In a sandbox with a read-only $HOME, dotnet and NuGet fail trying to write
  # files under $HOME:
  #   - ~/.dotnet/*.sentinel (first-use, ASP.NET cert, and toolpath sentinels)
  #   - ~/.dotnet/corefx/Runtime/SharedMemory/ (file-backed lock files that .NET
  #     on Linux uses for named cross-process mutexes such as NuGet-Migrations)
  #   - ~/.nuget/NuGet/NuGet.Config and ~/.local/share/NuGet/Migrations/
  #   - ~/.config/VintagestoryData/Logs/
  # Point HOME to a writable directory inside the gitignored obj/ folder instead.
  DOTNET_HOME="$ROOT/obj/dotnet-home"
  mkdir -p "$DOTNET_HOME"

  # Point NuGet at the existing (read-only) package cache before overriding HOME,
  # so packages do not need to be re-downloaded into DOTNET_HOME.
  # `${VAR:-default}` uses $NUGET_PACKAGES if the caller already set it, and
  # otherwise defaults to "$HOME/.nuget/packages".
  export NUGET_PACKAGES="${NUGET_PACKAGES:-$HOME/.nuget/packages}"

  # Redirect user-home writes (NuGet.Config, SharedMemory mutex files,
  # VintagestoryData/Logs) into the writable DOTNET_HOME directory.
  export HOME="$DOTNET_HOME"

  # Tell the dotnet CLI where to store its own state (e.g., .dotnet/*.sentinel)
  # rather than probing the system user database for the original home directory.
  export DOTNET_CLI_HOME="$DOTNET_HOME"

  # Suppress the "Welcome to .NET!" first-run banner when DOTNET_HOME is fresh.
  export DOTNET_NOLOGO=1

  # --no-restore avoids network access in the sandbox. Stream output directly to
  # the console and capture the exit code so that on failure we can check for
  # missing or outdated NuGet restore state below.
  EXIT_CODE=0
  dotnet test "$SLNX" -c Debug --no-restore "${DOTNET_ARGS[@]}" || EXIT_CODE=$?

  if [ "$EXIT_CODE" -ne 0 ]; then
    # `dotnet test` returns exit code 1 for any failure (test, build, or restore),
    # so inspect the filesystem for common NuGet setup/restore issues:
    #   1. The NuGet package cache directory is missing or empty.
    #   2. Any project in the .slnx file is missing its obj/project.assets.json.
    needs_restore=false
    cached_pkgs=("$NUGET_PACKAGES"/*)

    if [ ! -d "$NUGET_PACKAGES" ] || [ "${#cached_pkgs[@]}" -eq 0 ]; then
      needs_restore=true
    else
      for proj_path in "${PROJECT_PATHS[@]}"; do
        proj_dir="$(dirname "$ROOT/$proj_path")"
        if [ ! -f "$proj_dir/obj/project.assets.json" ]; then
          needs_restore=true
          break
        fi
      done
    fi

    if [ "$needs_restore" = true ]; then
      echo "" >&2
      echo "Hint: test.sh ran with --no-restore because \$HOME is read-only (sandbox mode)." >&2
      echo "NuGet packages appear to be missing or out of date; run 'dotnet restore' outside the sandbox first." >&2
    fi
  fi
  exit "$EXIT_CODE"
else
  exec dotnet test "$SLNX" -c Debug "${DOTNET_ARGS[@]}"
fi
