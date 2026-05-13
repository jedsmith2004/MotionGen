from __future__ import annotations

import argparse
import json
import shutil
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

import benchmark_local_planner as bench


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Combine separate local planner benchmark runs into a single comparison report."
    )
    parser.add_argument(
        "run_dirs",
        nargs="+",
        help="One or more benchmark run directories produced by benchmark_local_planner.py.",
    )
    return parser.parse_args()


def main() -> int:
    args = parse_args()
    run_dirs = [Path(run_dir).resolve() for run_dir in args.run_dirs]
    payloads = [load_run_payload(run_dir) for run_dir in run_dirs]
    validate_payloads(payloads)

    combined_records: list[dict[str, Any]] = []
    for payload in payloads:
        combined_records.extend(payload["records"])

    summary_by_generation = bench.build_generation_summary(combined_records)
    overview_summary = bench.build_overview_summary(combined_records)

    base_environment = dict(payloads[0]["environment"])
    source_runs = [str(payload["run_dir"]) for payload in payloads]
    merged_configs = []
    seen_configs = set()
    for config in bench.CONFIGS:
        if any(record.get("config") == config.slug for record in combined_records):
            merged_configs.append(
                {
                    "slug": config.slug,
                    "label": config.label,
                    "preload_model": config.preload_model,
                    "enable_cache": config.enable_cache,
                }
            )
            seen_configs.add(config.slug)
    for payload in payloads:
        for config in payload["environment"].get("configs", []):
            slug = config.get("slug")
            if slug and slug not in seen_configs:
                merged_configs.append(config)
                seen_configs.add(slug)

    combined_environment = base_environment
    combined_environment["captured_at_utc"] = datetime.now(timezone.utc).isoformat()
    combined_environment["configs"] = merged_configs
    combined_environment["source_runs"] = source_runs
    combined_environment["combined_from_separate_runs"] = True

    output_dir = prepare_output_dir()
    latest_dir = bench.ANALYSIS_ROOT / "latest_combined"
    latest_dir.mkdir(parents=True, exist_ok=True)

    raw_csv_path = output_dir / "raw_records.csv"
    generation_csv_path = output_dir / "summary_by_generation.csv"
    overview_csv_path = output_dir / "summary_overview.csv"
    summary_json_path = output_dir / "summary.json"
    report_path = output_dir / "report.md"
    end_to_end_chart_path = output_dir / "planner_end_to_end_by_generation.svg"
    request_chart_path = output_dir / "planner_request_only_by_generation.svg"
    grouped_chart_path = output_dir / "planner_first_vs_steady_state.svg"

    bench.write_csv(raw_csv_path, combined_records)
    bench.write_csv(generation_csv_path, summary_by_generation)
    bench.write_csv(overview_csv_path, overview_summary)

    summary_payload = {
        "environment": combined_environment,
        "record_count": len(combined_records),
        "records": combined_records,
        "summary_by_generation": summary_by_generation,
        "summary_overview": overview_summary,
    }
    summary_json_path.write_text(json.dumps(summary_payload, indent=2), encoding="utf-8")

    bench.render_line_chart_svg(
        output_path=end_to_end_chart_path,
        title="End-to-end decomposition latency by generation",
        x_label="Generation index within trial",
        y_label="Seconds",
        series=bench.build_chart_series(summary_by_generation, value_key="end_to_end_mean_seconds"),
    )
    bench.render_line_chart_svg(
        output_path=request_chart_path,
        title="Request-only decomposition latency by generation",
        x_label="Generation index within trial",
        y_label="Seconds",
        series=bench.build_chart_series(summary_by_generation, value_key="request_only_mean_seconds"),
    )
    bench.render_grouped_bar_chart_svg(
        output_path=grouped_chart_path,
        title="First request vs steady-state latency",
        y_label="Seconds",
        bars=bench.build_grouped_bar_series(overview_summary),
    )

    report_text = bench.build_report_markdown(
        environment=combined_environment,
        records=combined_records,
        summary_by_generation=summary_by_generation,
        overview_summary=overview_summary,
        end_to_end_chart_name=end_to_end_chart_path.name,
        request_chart_name=request_chart_path.name,
        grouped_chart_name=grouped_chart_path.name,
    )
    source_lines = ["", "## Source Runs", ""] + [f"- `{run_dir}`" for run_dir in source_runs]
    report_path.write_text(report_text.rstrip() + "\n" + "\n".join(source_lines) + "\n", encoding="utf-8")

    copy_latest(latest_dir, output_dir)

    print(f"Combined report written to {report_path}")
    print(f"Latest combined report: {latest_dir / 'report.md'}")
    return 0


def load_run_payload(run_dir: Path) -> dict[str, Any]:
    summary_path = run_dir / "summary.json"
    if not summary_path.exists():
        raise bench.BenchmarkError(f"summary.json not found in run directory: {run_dir}")
    payload = json.loads(summary_path.read_text(encoding="utf-8"))
    payload["run_dir"] = str(run_dir)
    return payload


def validate_payloads(payloads: list[dict[str, Any]]) -> None:
    if not payloads:
        raise bench.BenchmarkError("At least one run payload is required.")

    baseline_environment = payloads[0].get("environment", {})
    baseline_prompt = baseline_environment.get("user_prompt")
    baseline_prompt_asset = baseline_environment.get("planner_prompt_asset")
    baseline_context = baseline_environment.get("context_size")
    baseline_budgets = baseline_environment.get("max_token_budgets")

    for payload in payloads[1:]:
        environment = payload.get("environment", {})
        if environment.get("user_prompt") != baseline_prompt:
            raise bench.BenchmarkError("All runs must use the same benchmark user prompt to be combined.")
        if environment.get("planner_prompt_asset") != baseline_prompt_asset:
            raise bench.BenchmarkError("All runs must use the same planner prompt asset to be combined.")
        if environment.get("context_size") != baseline_context:
            raise bench.BenchmarkError("All runs must use the same context size to be combined.")
        if environment.get("max_token_budgets") != baseline_budgets:
            raise bench.BenchmarkError("All runs must use the same max token budgets to be combined.")


def prepare_output_dir() -> Path:
    bench.ANALYSIS_ROOT.mkdir(parents=True, exist_ok=True)
    timestamp = datetime.now(timezone.utc).strftime("combined_%Y%m%d_%H%M%S_utc")
    output_dir = bench.ANALYSIS_ROOT / timestamp
    output_dir.mkdir(parents=True, exist_ok=False)
    return output_dir


def copy_latest(latest_dir: Path, output_dir: Path) -> None:
    for file_name in [
        "raw_records.csv",
        "summary_by_generation.csv",
        "summary_overview.csv",
        "summary.json",
        "report.md",
        "planner_end_to_end_by_generation.svg",
        "planner_request_only_by_generation.svg",
        "planner_first_vs_steady_state.svg",
    ]:
        shutil.copy2(output_dir / file_name, latest_dir / file_name)
    (latest_dir / "latest_run.txt").write_text(str(output_dir), encoding="utf-8")


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except bench.BenchmarkError as exc:
        print(f"ERROR: {exc}")
        raise SystemExit(1)