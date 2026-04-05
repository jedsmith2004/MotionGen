import argparse
import hashlib
import json
import tarfile
import shutil
import sys
import tempfile
import urllib.request
import zipfile
from pathlib import Path, PurePosixPath
from typing import Any, Dict, List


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
            for member in archive.infolist():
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
        return

    tar_mode = "r:gz" if archive_format in ("tar.gz", "tgz") else "r:"
    with tarfile.open(archive_path, tar_mode) as archive:
        for member in archive.getmembers():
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

    with tempfile.TemporaryDirectory(prefix="motiongen_model_extract_") as tmp_dir:
        extracted_root = Path(tmp_dir) / "extracted"
        extracted_root.mkdir(parents=True, exist_ok=True)
        _extract_archive(downloaded_path, extracted_root, artifact)

        extracted_children = list(extracted_root.iterdir())
        if not extracted_children:
            raise RuntimeError(f"Archive '{artifact.get('name', downloaded_path.name)}' contained no installable files.")

        for child in extracted_children:
            destination = destination_root / child.name
            _remove_existing_path(destination)
            shutil.move(str(child), str(destination))


def _download_to(url: str, destination: Path) -> None:
    with urllib.request.urlopen(url) as response:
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
                    print(f"Downloading... {pct:0.1f}% ({downloaded}/{total} bytes)")
                else:
                    print(f"Downloading... {downloaded} bytes")


def _install_model(manifest: Dict[str, Any], backend_root: Path, model_id: str, base_url: str) -> Dict[str, Any]:
    model = next((item for item in manifest.get("models", []) if item.get("id") == model_id), None)
    if model is None:
        raise RuntimeError(f"Unknown model id: {model_id}")

    artifacts = model.get("artifacts", [])
    if not artifacts:
        raise RuntimeError(f"Model '{model_id}' has no artifacts in manifest.")

    current_status = _normalize_status(model, backend_root)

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
                print(f"Skipping {artifact_name} (required files already present)")
                continue
        else:
            if not output_rel:
                raise RuntimeError(f"Artifact missing output_path for model '{model_id}'.")

            output_abs = backend_root / output_rel
            output_abs.parent.mkdir(parents=True, exist_ok=True)

            if output_abs.exists():
                if not expected_sha:
                    print(f"Skipping {output_rel} (already present)")
                    continue

                current_sha = _sha256(output_abs)
                if current_sha == expected_sha:
                    print(f"Skipping {output_rel} (already present, checksum OK)")
                    continue

        url = _resolve_url(artifact, base_url)
        if not url:
            raise RuntimeError(
                f"Artifact '{artifact_name}' has no URL. "
                "Set artifact.url in the manifest or provide --base-url and artifact.download_name."
            )

        target_label = output_rel or "."
        print(f"Installing {artifact_name} -> {target_label}")

        with tempfile.TemporaryDirectory(prefix="motiongen_model_dl_") as tmp_dir:
            tmp_path = Path(tmp_dir) / "artifact.bin"
            _download_to(url, tmp_path)

            if expected_sha:
                actual_sha = _sha256(tmp_path)
                if actual_sha != expected_sha:
                    raise RuntimeError(
                        f"Checksum mismatch for {artifact_name}. expected={expected_sha} actual={actual_sha}"
                    )

            if artifact_kind == "archive":
                _install_archive_artifact(artifact, backend_root, tmp_path)
            else:
                _install_file_artifact(artifact, backend_root, tmp_path)

        current_status = _normalize_status(model, backend_root)

    return _normalize_status(model, backend_root)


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

    args = parser.parse_args()
    manifest_path = Path(args.manifest).resolve()
    backend_root = manifest_path.parent.parent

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
            status = _install_model(manifest, backend_root, args.model, args.base_url)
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
