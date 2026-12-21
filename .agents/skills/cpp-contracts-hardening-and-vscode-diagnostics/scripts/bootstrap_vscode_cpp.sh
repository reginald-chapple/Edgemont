#!/usr/bin/env bash
# Bootstraps a target C++23 VS Code repository with live clangd/clang-tidy
# safety-profile diagnostics, hardened CMakePresets.json, .vscode configuration,
# and (optionally) .agents/AGENTS.md + .agents/rules/AGENTS.md.

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SKILL_DIR="$(cd "${SCRIPT_DIR}/.." && pwd)"
REPO_ROOT="$(cd "${SKILL_DIR}/../.." && pwd)"
RES_DIR="${SKILL_DIR}/resources"

DRY_RUN=0
FORCE=0
WITH_AGENTS_RULES=0
TARGET_DIR=""

usage() {
    cat <<'EOF'
Usage: bootstrap_vscode_cpp.sh [--dry-run] [--force] [--with-agents-rules] <target-project-dir>

Options:
  --dry-run             Show files that would be created/updated without writing
  --force               Overwrite existing .clangd, .clang-tidy, CMakePresets.json, or .vscode files
  --with-agents-rules   Also install .agents/AGENTS.md and .agents/rules/AGENTS.md symlink
  -h, --help            Show this help text
EOF
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --dry-run) DRY_RUN=1; shift ;;
        --force) FORCE=1; shift ;;
        --with-agents-rules) WITH_AGENTS_RULES=1; shift ;;
        -h|--help) usage; exit 0 ;;
        -*)
            echo "Unknown flag: $1" >&2
            usage >&2
            exit 2
            ;;
        *)
            if [[ -n "${TARGET_DIR}" ]]; then
                echo "Error: multiple target directories specified." >&2
                exit 2
            fi
            TARGET_DIR="$1"
            shift
            ;;
    esac
done

if [[ -z "${TARGET_DIR}" ]]; then
    usage >&2
    exit 2
fi

if [[ ! -d "${TARGET_DIR}" ]]; then
    echo "Error: target directory '${TARGET_DIR}' does not exist." >&2
    exit 1
fi

TARGET_DIR="$(cd "${TARGET_DIR}" && pwd)"

install_file() {
    local src="$1"
    local dst="$2"
    if [[ -e "${dst}" && "${FORCE}" -eq 0 ]]; then
        echo "[skip] ${dst} already exists (pass --force to overwrite)"
        return 0
    fi
    if [[ "${DRY_RUN}" -eq 1 ]]; then
        echo "[dry-run] copy ${src} -> ${dst}"
        return 0
    fi
    mkdir -p "$(dirname "${dst}")"
    cp "${src}" "${dst}"
    echo "[installed] ${dst}"
}

install_file "${RES_DIR}/.clangd" "${TARGET_DIR}/.clangd"
install_file "${RES_DIR}/.clang-tidy" "${TARGET_DIR}/.clang-tidy"
install_file "${RES_DIR}/CMakePresets.json" "${TARGET_DIR}/CMakePresets.json"
install_file "${RES_DIR}/vscode-settings.json" "${TARGET_DIR}/.vscode/settings.json"
install_file "${RES_DIR}/vscode-tasks.json" "${TARGET_DIR}/.vscode/tasks.json"

if [[ "${WITH_AGENTS_RULES}" -eq 1 ]]; then
    AGENTS_SRC="${REPO_ROOT}/.agents/AGENTS.md"
    if [[ -f "${AGENTS_SRC}" ]]; then
        install_file "${AGENTS_SRC}" "${TARGET_DIR}/.agents/AGENTS.md"
        if [[ "${DRY_RUN}" -eq 1 ]]; then
            echo "[dry-run] symlink ${TARGET_DIR}/.agents/rules/AGENTS.md -> ../AGENTS.md"
        else
            mkdir -p "${TARGET_DIR}/.agents/rules"
            ln -sfn ../AGENTS.md "${TARGET_DIR}/.agents/rules/AGENTS.md"
            echo "[linked] ${TARGET_DIR}/.agents/rules/AGENTS.md -> ../AGENTS.md"
        fi
    else
        echo "[warn] ${AGENTS_SRC} not found; skipped .agents rules copy" >&2
    fi
fi

echo "Done. In VS Code, run 'CMake: Select Configure Preset' -> 'debug-strict' and 'clangd: Restart language server'."
