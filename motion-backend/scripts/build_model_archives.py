import argparse
import hashlib
import json
import sys
import zipfile
from pathlib import Path, PurePosixPath
from typing import Any, Dict, Iterable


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


def _pure_path(value: str) -> PurePosixPath:
    return PurePosixPath(value.replace("\\", "/").strip("/"))


def _is_under(path: PurePosixPath, prefix: PurePosixPath) -> bool:
    if not prefix.parts:
        return True
    return path.parts[: len(prefix.parts)] == prefix.parts


def _archive_member_name(file_path: PurePosixPath, output_root: PurePosixPath) -> str:
    if not _is_under(file_path, output_root):
        raise RuntimeError(f"Required file '{file_path}' is not inside archive output root '{output_root}'")

    member = PurePosixPath(*file_path.parts[len(output_root.parts) :])
    if not member.parts:
        raise RuntimeError(f"Required file '{file_path}' resolves to an empty archive member path")
    if any(part == ".." for part in member.parts):
        raise RuntimeError(f"Unsafe archive member path derived from '{file_path}'")
    return member.as_posix()


def _iter_files_for_artifact(model: Dict[str, Any], artifact: Dict[str, Any], backend_root: Path) -> Iterable[tuple[str, Path]]:
    output_root = _pure_path((artifact.get("output_path", "") or "").strip())
    seen: dict[str, Path] = {}

    for entry in model.get("required_files", []):
        rel_path = (entry.get("path", "") or "").strip()
        if rel_path:
            pure_rel_path = _pure_path(rel_path)
            if not _is_under(pure_rel_path, output_root):
                continue

            abs_path = backend_root / rel_path
            if not abs_path.exists() or not abs_path.is_file():
                raise RuntimeError(f"Required file missing for archive build: {rel_path}")

            member_name = _archive_member_name(pure_rel_path, output_root)
            if member_name in seen and seen[member_name] != abs_path:
                raise RuntimeError(f"Archive member collision for '{member_name}'")
            seen[member_name] = abs_path
            continue

        rel_glob = (entry.get("glob", "") or "").strip()
        if not rel_glob:
            continue

        matches = sorted(path for path in backend_root.glob(rel_glob) if path.is_file())
        if not matches:
            raise RuntimeError(f"Required glob had no matches for archive build: {rel_glob}")

        for match in matches:
            pure_rel_path = _pure_path(match.relative_to(backend_root).as_posix())
            if not _is_under(pure_rel_path, output_root):
                continue

            member_name = _archive_member_name(pure_rel_path, output_root)
            if member_name in seen and seen[member_name] != match:
                raise RuntimeError(f"Archive member collision for '{member_name}'")
            seen[member_name] = match

    if not seen:
        raise RuntimeError(
            f"Artifact '{artifact.get('name', output_root.as_posix())}' has no required files under '{output_root.as_posix()}'."
        )

    for member_name in sorted(seen):
        yield member_name, seen[member_name]


def _build_archive(archive_path: Path, files: list[tuple[str, Path]]) -> None:
    archive_path.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(archive_path, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        for member_name, source_path in files:
            archive.write(source_path, arcname=member_name)


def _release_url(base_url: str, download_name: str) -> str:
    return f"{base_url.rstrip('/')}/{download_name}"


def main() -> int:
    parser = argparse.ArgumentParser(description="Build model runtime asset archives from backend_manifest.json")
    parser.add_argument("--manifest", required=True, help="Path to backend manifest")
    parser.add_argument(
        "--output-dir",
        default="packaging/releases",
        help="Directory to write built archives into, relative to the backend root unless absolute.",
    )
    parser.add_argument(
        "--models",
        nargs="*",
        default=[],
        help="Optional list of model ids to build. Builds all archive-backed models when omitted.",
    )
    parser.add_argument(
        "--base-url",
        default="",
        help="Optional release download base URL, for example https://github.com/<owner>/<repo>/releases/download/<tag>",
    )
    parser.add_argument(
        "--update-manifest",
        action="store_true",
        help="Write artifact sha256 and, when --base-url is set, artifact.url back into the manifest.",
    )
    parser.add_argument(
        "--dry-run",
        action="store_true",
        help="Print the archive contents and planned metadata without writing archives.",
    )
    parser.add_argument(
        "--include-files",
        action="store_true",
        help="Include the full archive member list in the JSON output.",
    )

    args = parser.parse_args()
    manifest_path = Path(args.manifest).resolve()
    backend_root = manifest_path.parent.parent
    output_dir = Path(args.output_dir)
    if not output_dir.is_absolute():
        output_dir = backend_root / output_dir

    try:
        manifest = _load_manifest(manifest_path)
        selected_models = set(args.models)
        payload: list[dict[str, Any]] = []
        manifest_changed = False

        for model in manifest.get("models", []):
            model_id = model.get("id", "")
            if selected_models and model_id not in selected_models:
                continue

            for artifact in model.get("artifacts", []):
                kind = (artifact.get("kind", "") or "file").strip().lower()
                if kind != "archive":
                    continue

                download_name = (artifact.get("download_name", "") or "").strip()
                if not download_name:
                    raise RuntimeError(f"Archive artifact for model '{model_id}' is missing download_name")
                if (artifact.get("archive_format", "") or "zip").strip().lower() != "zip":
                    raise RuntimeError(f"Only zip archive publishing is supported by this builder: {download_name}")

                files = list(_iter_files_for_artifact(model, artifact, backend_root))
                archive_path = output_dir / download_name
                if not args.dry_run:
                    _build_archive(archive_path, files)
                    archive_sha256 = _sha256(archive_path)
                    archive_size = archive_path.stat().st_size
                else:
                    archive_sha256 = ""
                    archive_size = 0

                artifact_summary = {
                    "model": model_id,
                    "artifact": artifact.get("name", download_name),
                    "download_name": download_name,
                    "archive_path": str(archive_path),
                    "file_count": len(files),
                    "sha256": archive_sha256,
                    "size_bytes": archive_size,
                }

                if args.include_files:
                    artifact_summary["files"] = [member_name for member_name, _ in files]

                if args.base_url:
                    artifact_summary["url"] = _release_url(args.base_url, download_name)

                payload.append(artifact_summary)

                if args.update_manifest and not args.dry_run:
                    artifact["sha256"] = archive_sha256
                    if args.base_url:
                        artifact["url"] = _release_url(args.base_url, download_name)
                    manifest_changed = True

        if selected_models:
            built_models = {item["model"] for item in payload}
            missing_models = sorted(selected_models - built_models)
            if missing_models:
                raise RuntimeError(f"No archive artifacts found for model ids: {', '.join(missing_models)}")

        if args.update_manifest and not args.dry_run and manifest_changed:
            manifest_path.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")

        print(json.dumps(payload, indent=2))
        return 0
    except Exception as ex:
        print(json.dumps({"ok": False, "error": str(ex)}))
        return 1


if __name__ == "__main__":
    raise SystemExit(main())