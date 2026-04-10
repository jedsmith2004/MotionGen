import argparse
import hashlib
import json
import os
import subprocess
import tarfile
import shutil
import sys
import tempfile
import urllib.request
import zipfile
from pathlib import Path, PurePosixPath
from typing import Any, Dict, List


BACKEND_ROOT = Path(__file__).resolve().parent.parent
SERVER_ROOT = BACKEND_ROOT / "server"
if str(SERVER_ROOT) not in sys.path:
    sys.path.insert(0, str(SERVER_ROOT))

from runtime_env import load_backend_environment


def _load_manifest(path: Path) -> Dict[str, Any]:
    if not path.exists():
        raise RuntimeError(f"Manifest not found: {path}")
    return json.loads(path.read_text(encoding="utf-8-sig"))


def _sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest().lower()


def _normalize_status(model: Dict[str, Any], backend_root: Path) -> Dict[str, Any]:
    missing: List[str] = []
    corrupt: List[str] = []

    for entry in model.get("required_files", []):
        rel_glob = (entry.get("glob", "") or "").strip()
        if rel_glob:
            matches = list(backend_root.glob(rel_glob))
            if not matches:
                missing.append(rel_glob)
            continue

        rel_path = entry.get("path", "")
        expected_sha = (entry.get("sha256", "") or "").strip().lower()
        abs_path = backend_root / rel_path
        if not abs_path.exists():
            missing.append(rel_path)
            continue
        if expected_sha:
            actual = _sha256(abs_path)
            if actual != expected_sha:
                corrupt.append(rel_path)

    status = "installed"
    if corrupt:
        status = "corrupt"
    elif missing:
        status = "missing"

    return {
        "id": model.get("id", ""),
        "display_name": model.get("display_name", model.get("id", "")),
        "status": status,
        "install_root": model.get("install_root", ""),
        "missing_files": missing,
        "corrupt_files": corrupt,
        "notes": model.get("notes", []),
    }


def _resolve_url(artifact: Dict[str, Any], base_url: str) -> str:
    url = (artifact.get("url", "") or "").strip()
    if url:
        return url

    download_name = (artifact.get("download_name", "") or "").strip()
    rel = download_name or (artifact.get("output_path", "") or "").replace("\\", "/").lstrip("/")
    if base_url and rel:
        return f"{base_url.rstrip('/')}/{rel}"

    return ""


def _artifact_kind(artifact: Dict[str, Any]) -> str:
    return ((artifact.get("kind", "") or artifact.get("type", "") or "file").strip().lower())


def _remove_existing_path(path: Path) -> None:
    if not path.exists():
        return
    if path.is_dir() and not path.is_symlink():
        shutil.rmtree(path)
        return
    path.unlink()


def _normalize_windows_path_fragment(value: str) -> str:
    return (value or "").replace("\\", "/").strip().lower()


def _is_local_llm_model(model: Dict[str, Any]) -> bool:
    install_root = _normalize_windows_path_fragment((model.get("install_root", "") or ""))
    if "tools/local-llm" in install_root:
        return True

    for entry in model.get("required_files", []):
        rel_path = _normalize_windows_path_fragment((entry.get("path", "") or entry.get("glob", "")))
        if "tools/local-llm" in rel_path or rel_path.endswith("llama-server.exe"):
            return True

    return False


def _load_windows_processes_by_name(process_name: str) -> List[Dict[str, Any]]:
    if os.name != "nt":
        return []

    powershell_script = (
        "$ErrorActionPreference='Stop';"
        f"$procs = Get-CimInstance Win32_Process -Filter \"name = '{process_name}'\" | "
        "Select-Object ProcessId, ExecutablePath, CommandLine;"
        "if ($null -eq $procs) { '[]' } else { $procs | ConvertTo-Json -Compress }"
    )

    try:
        result = subprocess.run(
            ["powershell", "-NoProfile", "-Command", powershell_script],
            capture_output=True,
            text=True,
            timeout=20,
        )
    except (FileNotFoundError, subprocess.TimeoutExpired, OSError):
        return []

    if result.returncode != 0:
        return []

    payload = (result.stdout or "[]").strip() or "[]"
    try:
        parsed = json.loads(payload)
    except json.JSONDecodeError:
        return []

    if isinstance(parsed, dict):
        return [parsed]
    if isinstance(parsed, list):
        return [entry for entry in parsed if isinstance(entry, dict)]
    return []


def _stop_windows_local_llm_processes(backend_root: Path, model: Dict[str, Any]) -> None:
    if os.name != "nt" or not _is_local_llm_model(model):
        return

    install_root = (model.get("install_root", "") or "").strip()
    if not install_root:
        return

    install_abs = (backend_root / install_root).resolve()
    normalized_install_root = _normalize_windows_path_fragment(str(install_abs))
    normalized_runtime_exe = _normalize_windows_path_fragment(str((install_abs / "runtime" / "llama-server.exe").resolve()))
    stopped_pids: List[str] = []

    for process in _load_windows_processes_by_name("llama-server.exe"):
        pid = process.get("ProcessId")
        command_line = _normalize_windows_path_fragment(str(process.get("CommandLine") or ""))
        executable_path = _normalize_windows_path_fragment(str(process.get("ExecutablePath") or ""))

        if normalized_install_root not in command_line \
            and normalized_install_root not in executable_path \
            and normalized_runtime_exe not in command_line \
            and normalized_runtime_exe not in executable_path:
            continue

        try:
            result = subprocess.run(
                ["taskkill", "/PID", str(pid), "/F", "/T"],
                capture_output=True,
                text=True,
                timeout=20,
            )
        except (FileNotFoundError, subprocess.TimeoutExpired, OSError):
            continue

        if result.returncode == 0:
            stopped_pids.append(str(pid))

    if stopped_pids:
        print(
            "Stopped running local planner processes before install: " + ", ".join(stopped_pids),
            flush=True,
        )


def _format_permission_denied_error(model: Dict[str, Any], artifact_name: str, output_rel: str, ex: PermissionError) -> str:
    target = ex.filename or output_rel or artifact_name
    target_display = str(target)
    message = f"Permission denied while installing '{artifact_name}' to '{target_display}'."

    if _is_local_llm_model(model):
        message += " Close any running MotionGen local planner processes and retry. The installer now tries to stop local llama-server.exe instances automatically, but Windows may still be holding a runtime file open."

    return message


def _resolve_archive_format(artifact: Dict[str, Any], downloaded_path: Path) -> str:
    archive_format = (artifact.get("archive_format", "") or "").strip().lower()
    if archive_format in ("zip", "tar", "tar.gz", "tgz"):
        return archive_format

    candidate = ((artifact.get("download_name", "") or artifact.get("url", "") or downloaded_path.name).strip().lower())
    if candidate.endswith(".zip"):
        return "zip"
    if candidate.endswith(".tar.gz") or candidate.endswith(".tgz"):
        return "tar.gz"
    if candidate.endswith(".tar"):
        return "tar"

    raise RuntimeError(
        f"Could not determine archive format for artifact '{artifact.get('name', downloaded_path.name)}'. "
        "Set artifact.archive_format to zip, tar, tar.gz, or tgz."
    )


def _resolve_archive_member_path(member_name: str, strip_prefix: str) -> PurePosixPath | None:
    normalized = PurePosixPath(member_name.replace("\\", "/").lstrip("/"))
    if normalized.is_absolute() or any(part == ".." for part in normalized.parts):
        raise RuntimeError(f"Unsafe archive member path: {member_name}")
    if not normalized.parts:
        return None

    if normalized.parts[0] == "__MACOSX":
        return None
    if any(part == ".DS_Store" or part.startswith("._") for part in normalized.parts):
        return None

    prefix = PurePosixPath((strip_prefix or "").replace("\\", "/").strip("/"))
    if prefix.parts:
        if normalized.parts[: len(prefix.parts)] != prefix.parts:
            return None
        normalized = PurePosixPath(*normalized.parts[len(prefix.parts) :])
        if not normalized.parts:
            return None

    return normalized


def _extract_archive(archive_path: Path, destination_root: Path, artifact: Dict[str, Any]) -> None:
    archive_format = _resolve_archive_format(artifact, archive_path)
    strip_prefix = (artifact.get("strip_prefix", "") or "").strip()

    if archive_format == "zip":
        with zipfile.ZipFile(archive_path) as archive:
            members = archive.infolist()
            total = len(members)
            for i, member in enumerate(members, 1):
                rel_path = _resolve_archive_member_path(member.filename, strip_prefix)
                if rel_path is None:
                    continue

                destination = destination_root / rel_path
                if member.is_dir():
                    destination.mkdir(parents=True, exist_ok=True)
                    continue

                destination.parent.mkdir(parents=True, exist_ok=True)
                with archive.open(member, "r") as source, destination.open("wb") as handle:
                    shutil.copyfileobj(source, handle)

                if total > 100 and i % max(1, total // 20) == 0:
                    print(f"Extracting... {i}/{total} files ({100.0*i/total:.0f}%)", flush=True)
        return

    tar_mode = "r:gz" if archive_format in ("tar.gz", "tgz") else "r:"
    with tarfile.open(archive_path, tar_mode) as archive:
        members = archive.getmembers()
        total = len(members)
        for i, member in enumerate(members, 1):
            rel_path = _resolve_archive_member_path(member.name, strip_prefix)
            if rel_path is None:
                continue

            destination = destination_root / rel_path
            if member.isdir():
                destination.mkdir(parents=True, exist_ok=True)
                continue
            if not member.isfile():
                raise RuntimeError(
                    f"Unsupported archive member type for {member.name}. Only regular files and directories are supported."
                )

            destination.parent.mkdir(parents=True, exist_ok=True)
            source = archive.extractfile(member)
            if source is None:
                raise RuntimeError(f"Could not extract archive member: {member.name}")

            with source, destination.open("wb") as handle:
                shutil.copyfileobj(source, handle)

            if total > 100 and i % max(1, total // 20) == 0:
                print(f"Extracting... {i}/{total} files ({100.0*i/total:.0f}%)", flush=True)


def _install_file_artifact(artifact: Dict[str, Any], backend_root: Path, downloaded_path: Path) -> None:
    output_rel = (artifact.get("output_path", "") or "").strip()
    if not output_rel:
        raise RuntimeError(f"Artifact missing output_path for '{artifact.get('name', downloaded_path.name)}'.")

    output_abs = backend_root / output_rel
    output_abs.parent.mkdir(parents=True, exist_ok=True)
    shutil.move(str(downloaded_path), str(output_abs))


def _install_archive_artifact(artifact: Dict[str, Any], backend_root: Path, downloaded_path: Path) -> None:
    output_rel = (artifact.get("output_path", "") or ".").strip()
    destination_root = backend_root if output_rel in ("", ".") else backend_root / output_rel
    destination_root.mkdir(parents=True, exist_ok=True)

    # Extract directly into the destination to avoid a slow temp-dir copy pass.
    _extract_archive(downloaded_path, destination_root, artifact)
    print(f"Extraction complete.", flush=True)


def _resolve_github_asset_url(url: str, token: str) -> str:
    """For private GitHub repos, convert a /releases/download/ URL to an API asset URL."""
    import re
    # Match: https://github.com/{owner}/{repo}/releases/download/{tag}/{filename}
    m = re.match(
        r"https://github\.com/([^/]+)/([^/]+)/releases/download/([^/]+)/(.+)", url
    )
    if not m:
        return url  # Not a GitHub release URL, return as-is

    owner, repo, tag, filename = m.groups()
    api_url = f"https://api.github.com/repos/{owner}/{repo}/releases/tags/{tag}"
    req = urllib.request.Request(api_url, headers={
        "Authorization": f"token {token}",
        "Accept": "application/vnd.github+json",
        "User-Agent": "MotionGen-ModelManager",
    })
    with urllib.request.urlopen(req) as resp:
        release = json.loads(resp.read())

    for asset in release.get("assets", []):
        if asset.get("name") == filename:
            return asset["url"]  # Returns the API URL for the asset

    raise RuntimeError(f"Asset '{filename}' not found in release '{tag}'")


def _download_to(url: str, destination: Path, token: str = "") -> None:
    headers: Dict[str, str] = {"User-Agent": "MotionGen-ModelManager"}
    actual_url = url
    if token and "github.com" in url:
        actual_url = _resolve_github_asset_url(url, token)
        headers["Authorization"] = f"token {token}"
        headers["Accept"] = "application/octet-stream"
    req = urllib.request.Request(actual_url, headers=headers)
    with urllib.request.urlopen(req) as response:
        total = int(response.headers.get("Content-Length") or 0)
        downloaded = 0
        with destination.open("wb") as handle:
            while True:
                chunk = response.read(1024 * 1024)
                if not chunk:
                    break
                handle.write(chunk)
                downloaded += len(chunk)
                if total > 0:
                    pct = (downloaded / total) * 100.0
                    print(f"Downloading... {pct:0.1f}% ({downloaded}/{total} bytes)", flush=True)
                else:
                    print(f"Downloading... {downloaded} bytes", flush=True)


def _uninstall_model(manifest: Dict[str, Any], backend_root: Path, model_id: str) -> Dict[str, Any]:
    model = next((item for item in manifest.get("models", []) if item.get("id") == model_id), None)
    if model is None:
        raise RuntimeError(f"Unknown model id: {model_id}")

    install_root = (model.get("install_root", "") or "").strip()
    if not install_root:
        raise RuntimeError(f"Model '{model_id}' has no install_root defined.")

    install_abs = backend_root / install_root
    if not install_abs.exists():
        print(f"Nothing to remove (not found: {install_abs})", flush=True)
        return _normalize_status(model, backend_root)

    # Derive the set of top-level subdirectories to remove from the
    # required_files paths so we don't nuke an entire git-submodule directory
    # (which may contain source code that isn't part of the model archive).
    install_root_posix = PurePosixPath(install_root.replace("\\", "/"))
    subdirs_to_remove: set[str] = set()
    for entry in model.get("required_files", []):
        rel_path = (entry.get("path", "") or entry.get("glob", "")).strip()
        if not rel_path:
            continue
        try:
            relative = PurePosixPath(rel_path.replace("\\", "/")).relative_to(install_root_posix)
        except ValueError:
            continue
        if relative.parts:
            subdirs_to_remove.add(relative.parts[0])

    if subdirs_to_remove:
        for subdir in sorted(subdirs_to_remove):
            target = install_abs / subdir
            if target.exists():
                if target.is_dir() and not target.is_symlink():
                    shutil.rmtree(target)
                else:
                    target.unlink()
                print(f"Removed {target}", flush=True)
    else:
        shutil.rmtree(install_abs)
        print(f"Removed {install_abs}", flush=True)

    return _normalize_status(model, backend_root)


def _install_model(manifest: Dict[str, Any], backend_root: Path, model_id: str, base_url: str, token: str = "") -> Dict[str, Any]:
    model = next((item for item in manifest.get("models", []) if item.get("id") == model_id), None)
    if model is None:
        raise RuntimeError(f"Unknown model id: {model_id}")

    artifacts = model.get("artifacts", [])
    if not artifacts:
        raise RuntimeError(f"Model '{model_id}' has no artifacts in manifest.")

    current_status = _normalize_status(model, backend_root)
    _stop_windows_local_llm_processes(backend_root, model)

    for artifact in artifacts:
        artifact_kind = _artifact_kind(artifact)
        if artifact_kind not in ("file", "archive"):
            raise RuntimeError(
                f"Unsupported artifact kind '{artifact_kind}' for model '{model_id}'. "
                "Use 'file' or 'archive'."
            )

        artifact_name = artifact.get("name", "") or artifact.get("output_path", "") or model_id
        expected_sha = (artifact.get("sha256", "") or "").strip().lower()
        output_rel = (artifact.get("output_path", "") or "").strip()

        if artifact_kind == "archive":
            if current_status.get("status") == "installed" and not expected_sha:
                print(f"Skipping {artifact_name} (required files already present)", flush=True)
                continue
        else:
            if not output_rel:
                raise RuntimeError(f"Artifact missing output_path for model '{model_id}'.")

            output_abs = backend_root / output_rel
            output_abs.parent.mkdir(parents=True, exist_ok=True)

            if output_abs.exists():
                if not expected_sha:
                    print(f"Skipping {output_rel} (already present)", flush=True)
                    continue

                current_sha = _sha256(output_abs)
                if current_sha == expected_sha:
                    print(f"Skipping {output_rel} (already present, checksum OK)", flush=True)
                    continue

        url = _resolve_url(artifact, base_url)
        if not url:
            raise RuntimeError(
                f"Artifact '{artifact_name}' has no URL. "
                "Set artifact.url in the manifest or provide --base-url and artifact.download_name."
            )

        target_label = output_rel or "."
        print(f"Installing {artifact_name} -> {target_label}", flush=True)

        with tempfile.TemporaryDirectory(prefix="motiongen_model_dl_") as tmp_dir:
            tmp_path = Path(tmp_dir) / "artifact.bin"
            _download_to(url, tmp_path, token=token)

            if expected_sha:
                actual_sha = _sha256(tmp_path)
                if actual_sha != expected_sha:
                    raise RuntimeError(
                        f"Checksum mismatch for {artifact_name}. expected={expected_sha} actual={actual_sha}"
                    )

            try:
                if artifact_kind == "archive":
                    _install_archive_artifact(artifact, backend_root, tmp_path)
                else:
                    _install_file_artifact(artifact, backend_root, tmp_path)
            except PermissionError as ex:
                raise RuntimeError(_format_permission_denied_error(model, artifact_name, output_rel, ex)) from ex

        current_status = _normalize_status(model, backend_root)

    _repair_git_submodule(backend_root, model)

    return _normalize_status(model, backend_root)


def _repair_git_submodule(backend_root: Path, model: Dict[str, Any]) -> None:
    """Re-initialise the git submodule for a model if its source tree is missing."""
    install_root = (model.get("install_root", "") or "").strip()
    if not install_root:
        return

    install_abs = backend_root / install_root

    # Heuristic: if a .git file (submodule marker) doesn't exist inside
    # install_root, check whether the *parent repo* tracks it as a submodule.
    git_marker = install_abs / ".git"
    if git_marker.exists():
        return  # Already checked out

    # Walk up to find the repo root
    repo_root: Path | None = None
    candidate = backend_root
    for _ in range(10):
        if (candidate / ".git").exists():
            repo_root = candidate
            break
        parent = candidate.parent
        if parent == candidate:
            break
        candidate = parent

    if repo_root is None:
        return

    try:
        result = subprocess.run(
            ["git", "submodule", "status", install_root.replace("\\", "/")],
            cwd=str(repo_root),
            capture_output=True,
            text=True,
            timeout=10,
        )
        # Prefix '-' means not initialised; prefix ' ' means initialised
        if result.returncode != 0 or not result.stdout.strip().startswith("-"):
            return

        print(f"Re-initialising git submodule at {install_root}...", flush=True)
        subprocess.run(
            ["git", "submodule", "update", "--init", install_root.replace("\\", "/")],
            cwd=str(repo_root),
            capture_output=True,
            text=True,
            timeout=120,
        )
        print("Submodule restored.", flush=True)
    except (FileNotFoundError, subprocess.TimeoutExpired, OSError):
        pass  # git not available or timed out — skip silently


def main() -> int:
    parser = argparse.ArgumentParser(description="MotionGen model install/status manager")
    subparsers = parser.add_subparsers(dest="command", required=True)

    status_parser = subparsers.add_parser("status", help="Get install status for all models")
    status_parser.add_argument("--manifest", required=True, help="Path to backend manifest")

    install_parser = subparsers.add_parser("install", help="Install a model from manifest artifacts")
    install_parser.add_argument("--manifest", required=True, help="Path to backend manifest")
    install_parser.add_argument("--model", required=True, help="Model id to install")
    install_parser.add_argument(
        "--base-url",
        default="",
        help="Optional base URL used when artifact.url is empty (appended with artifact output_path).",
    )
    install_parser.add_argument(
        "--token",
        default="",
        help="GitHub personal access token for private repo release downloads.",
    )

    uninstall_parser = subparsers.add_parser("uninstall", help="Uninstall a model by removing its install_root")
    uninstall_parser.add_argument("--manifest", required=True, help="Path to backend manifest")
    uninstall_parser.add_argument("--model", required=True, help="Model id to uninstall")

    args = parser.parse_args()
    manifest_path = Path(args.manifest).resolve()
    backend_root = manifest_path.parent.parent

    load_backend_environment(backend_root)

    try:
        manifest = _load_manifest(manifest_path)
        if args.command == "status":
            payload = {
                "backend_version": manifest.get("version", "unknown"),
                "models": [_normalize_status(model, backend_root) for model in manifest.get("models", [])],
            }
            print(json.dumps(payload))
            return 0

        if args.command == "install":
            token = args.token or os.environ.get("GITHUB_CLASSIC_TOKEN", "") or os.environ.get("GITHUB_TOKEN", "")
            status = _install_model(manifest, backend_root, args.model, args.base_url, token=token)
            payload = {
                "ok": True,
                "model": args.model,
                "status": status,
            }
            print(json.dumps(payload))
            return 0

        if args.command == "uninstall":
            status = _uninstall_model(manifest, backend_root, args.model)
            payload = {
                "ok": True,
                "model": args.model,
                "status": status,
            }
            print(json.dumps(payload))
            return 0

        raise RuntimeError(f"Unknown command: {args.command}")
    except Exception as ex:
        print(json.dumps({"ok": False, "error": str(ex)}))
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
