from __future__ import annotations

import argparse
import csv
import hashlib
import html
import json
import math
import os
import platform
import shutil
import statistics
import subprocess
import sys
import textwrap
import time
import urllib.error
import urllib.request
from dataclasses import dataclass
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Iterable, Sequence


BACKEND_ROOT = Path(__file__).resolve().parents[1]
WORKSPACE_ROOT = BACKEND_ROOT.parent
UNITY_PROMPT_ASSET = WORKSPACE_ROOT / "Dissertation Plugin Playground" / "Assets" / "MotionGen" / "Editor" / "MotionGenCompositionPlannerPrompt.txt"
ANALYSIS_ROOT = BACKEND_ROOT / "analysis" / "local_planner_benchmark"
DEFAULT_RUNTIME_PATH = BACKEND_ROOT / "tools" / "local-llm" / "runtime" / "llama-server.exe"
DEFAULT_MODELS_DIR = BACKEND_ROOT / "tools" / "local-llm" / "models"
DEFAULT_ALIAS = "motiongen-gemma-local"
DEFAULT_CONTEXT_SIZE = 8192
DEFAULT_PORT_BASE = 8091
DEFAULT_TRIALS = 3
DEFAULT_GENERATIONS = 5
DEFAULT_REQUEST_TIMEOUT_SECONDS = 180.0
DEFAULT_STARTUP_TIMEOUT_SECONDS = 300.0
DEFAULT_MAX_TOKEN_BUDGETS = [896, 1280, 1792]
DEFAULT_USER_PROMPT = (
    "A person walks forward, turns around, raises a hand and knocks, steps back, "
    "waits briefly, then walks forward and sits down."
)
AVAILABLE_MODEL_TOKENS = ["T2M_GPT", "MOMASK", "MDM"]
DEFAULT_MODEL_TOKEN = "MOMASK"
COLOR_BY_CONFIG = {
    "no_optimisations": "#8c2d04",
    "preload_only": "#1b6ca8",
    "kv_cache_only": "#2b9348",
    "preload_and_kv_cache": "#7b2cbf",
}


@dataclass(frozen=True)
class BenchmarkConfig:
    slug: str
    label: str
    preload_model: bool
    enable_cache: bool


@dataclass
class RequestResult:
    elapsed_seconds: float
    attempts: int
    max_tokens: int
    finish_reason: str
    segments_count: int
    transitions_count: int
    created_anchors_count: int
    prompt_tokens: int | None
    completion_tokens: int | None
    total_tokens: int | None
    raw_response_text: str


CONFIGS = [
    BenchmarkConfig("no_optimisations", "No optimisations", preload_model=False, enable_cache=False),
    BenchmarkConfig("preload_only", "Preload only", preload_model=True, enable_cache=False),
    BenchmarkConfig("kv_cache_only", "KV cache only", preload_model=False, enable_cache=True),
    BenchmarkConfig("preload_and_kv_cache", "Preload + KV cache", preload_model=True, enable_cache=True),
]
CONFIG_BY_SLUG = {config.slug: config for config in CONFIGS}


class BenchmarkError(RuntimeError):
    pass


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Benchmark MotionGen local planner decomposition latency entirely from the backend."
    )
    parser.add_argument("--prompt", default=DEFAULT_USER_PROMPT, help="User motion prompt to decompose.")
    parser.add_argument(
        "--configs",
        default=",".join(config.slug for config in CONFIGS),
        help="Comma-separated config slugs to run.",
    )
    parser.add_argument("--trials", type=int, default=DEFAULT_TRIALS, help="Independent trials per configuration.")
    parser.add_argument(
        "--generations",
        type=int,
        default=DEFAULT_GENERATIONS,
        help="Sequential decomposition requests per trial.",
    )
    parser.add_argument("--context-size", type=int, default=DEFAULT_CONTEXT_SIZE, help="llama.cpp context size.")
    parser.add_argument("--port-base", type=int, default=DEFAULT_PORT_BASE, help="Base port for benchmark runs.")
    parser.add_argument(
        "--runtime-path",
        default=str(DEFAULT_RUNTIME_PATH),
        help="Path to llama-server.exe.",
    )
    parser.add_argument(
        "--model-path",
        default=str(resolve_default_model_path()),
        help="Path to the GGUF model file.",
    )
    parser.add_argument("--alias", default=DEFAULT_ALIAS, help="Model alias exposed by llama-server.")
    parser.add_argument(
        "--startup-timeout",
        type=float,
        default=DEFAULT_STARTUP_TIMEOUT_SECONDS,
        help="Seconds to wait for /v1/health readiness.",
    )
    parser.add_argument(
        "--request-timeout",
        type=float,
        default=DEFAULT_REQUEST_TIMEOUT_SECONDS,
        help="Seconds to wait per chat completion request.",
    )
    parser.add_argument(
        "--max-token-budgets",
        default=",".join(str(value) for value in DEFAULT_MAX_TOKEN_BUDGETS),
        help="Comma-separated max_tokens retry budgets.",
    )
    return parser.parse_args()


def resolve_default_model_path() -> Path:
    preferred_names = [
        "gemma-4-E2B-it-Q4_K_M.gguf",
        "gemma-4-e2b-it-Q4_K_M.gguf",
        "gemma-4-E2B-it-Q5_K_M.gguf",
        "gemma-4-e2b-it-Q5_K_M.gguf",
        "gemma-4-E2B-it-Q6_K.gguf",
        "gemma-4-e2b-it-Q6_K.gguf",
        "gemma-4-E2B-it-Q8_0.gguf",
        "gemma-4-e2b-it-Q8_0.gguf",
    ]
    for name in preferred_names:
        candidate = DEFAULT_MODELS_DIR / name
        if candidate.exists():
            return candidate

    for candidate in sorted(DEFAULT_MODELS_DIR.glob("*.gguf")):
        lower_name = candidate.name.lower()
        if lower_name.startswith("mmproj"):
            continue
        if "gemma-4" in lower_name:
            return candidate

    return DEFAULT_MODELS_DIR / preferred_names[0]


def parse_config_selection(value: str) -> list[BenchmarkConfig]:
    slugs = [token.strip() for token in value.split(",") if token.strip()]
    if not slugs:
        raise BenchmarkError("At least one benchmark configuration must be selected.")

    configs: list[BenchmarkConfig] = []
    for slug in slugs:
        config = CONFIG_BY_SLUG.get(slug)
        if config is None:
            valid = ", ".join(CONFIG_BY_SLUG)
            raise BenchmarkError(f"Unknown config '{slug}'. Valid values: {valid}.")
        configs.append(config)

    return configs


def parse_budget_list(value: str) -> list[int]:
    budgets = [int(token.strip()) for token in value.split(",") if token.strip()]
    if not budgets:
        raise BenchmarkError("At least one max token budget is required.")
    return budgets


def main() -> int:
    args = parse_args()
    configs = parse_config_selection(args.configs)
    max_token_budgets = parse_budget_list(args.max_token_budgets)
    runtime_path = Path(args.runtime_path).resolve()
    model_path = Path(args.model_path).resolve()

    validate_inputs(args, runtime_path, model_path)

    system_prompt = build_system_prompt(load_prompt_template())
    user_prompt = build_user_prompt(args.prompt)
    run_dir = prepare_run_directory()
    latest_dir = ANALYSIS_ROOT / "latest"
    latest_dir.mkdir(parents=True, exist_ok=True)
    log_dir = run_dir / "logs"
    log_dir.mkdir(parents=True, exist_ok=True)

    environment = gather_environment_metadata(
        args=args,
        runtime_path=runtime_path,
        model_path=model_path,
        configs=configs,
        max_token_budgets=max_token_budgets,
    )

    records: list[dict[str, Any]] = []

    print(f"Writing benchmark artifacts to {run_dir}")
    print(f"Prompt asset: {UNITY_PROMPT_ASSET}")
    print(f"Model: {model_path.name}")
    sys.stdout.flush()

    for config_index, config in enumerate(configs):
        print(f"\n=== {config.label} ===")
        sys.stdout.flush()
        for trial_index in range(1, args.trials + 1):
            port = args.port_base + config_index * 100 + trial_index
            trial_records = run_trial(
                config=config,
                trial_index=trial_index,
                port=port,
                runtime_path=runtime_path,
                model_path=model_path,
                alias=args.alias,
                context_size=args.context_size,
                generations=args.generations,
                startup_timeout_seconds=args.startup_timeout,
                request_timeout_seconds=args.request_timeout,
                max_token_budgets=max_token_budgets,
                system_prompt=system_prompt,
                user_prompt=user_prompt,
                log_dir=log_dir,
            )
            records.extend(trial_records)

    if not records:
        raise BenchmarkError("No benchmark records were produced.")

    summary_by_generation = build_generation_summary(records)
    overview_summary = build_overview_summary(records)
    summary_payload = build_summary_payload(environment, records, summary_by_generation, overview_summary)

    raw_csv_path = run_dir / "raw_records.csv"
    generation_csv_path = run_dir / "summary_by_generation.csv"
    overview_csv_path = run_dir / "summary_overview.csv"
    summary_json_path = run_dir / "summary.json"
    report_path = run_dir / "report.md"
    end_to_end_chart_path = run_dir / "planner_end_to_end_by_generation.svg"
    request_chart_path = run_dir / "planner_request_only_by_generation.svg"
    grouped_chart_path = run_dir / "planner_first_vs_steady_state.svg"

    write_csv(raw_csv_path, records)
    write_csv(generation_csv_path, summary_by_generation)
    write_csv(overview_csv_path, overview_summary)
    summary_json_path.write_text(json.dumps(summary_payload, indent=2), encoding="utf-8")

    render_line_chart_svg(
        output_path=end_to_end_chart_path,
        title="End-to-end decomposition latency by generation",
        x_label="Generation index within trial",
        y_label="Seconds",
        series=build_chart_series(summary_by_generation, value_key="end_to_end_mean_seconds"),
    )
    render_line_chart_svg(
        output_path=request_chart_path,
        title="Request-only decomposition latency by generation",
        x_label="Generation index within trial",
        y_label="Seconds",
        series=build_chart_series(summary_by_generation, value_key="request_only_mean_seconds"),
    )
    render_grouped_bar_chart_svg(
        output_path=grouped_chart_path,
        title="First request vs steady-state latency",
        y_label="Seconds",
        bars=build_grouped_bar_series(overview_summary),
    )

    report_path.write_text(
        build_report_markdown(
            environment=environment,
            records=records,
            summary_by_generation=summary_by_generation,
            overview_summary=overview_summary,
            end_to_end_chart_name=end_to_end_chart_path.name,
            request_chart_name=request_chart_path.name,
            grouped_chart_name=grouped_chart_path.name,
        ),
        encoding="utf-8",
    )

    copy_latest_artifacts(
        latest_dir=latest_dir,
        run_dir=run_dir,
        raw_csv_path=raw_csv_path,
        generation_csv_path=generation_csv_path,
        overview_csv_path=overview_csv_path,
        summary_json_path=summary_json_path,
        report_path=report_path,
        end_to_end_chart_path=end_to_end_chart_path,
        request_chart_path=request_chart_path,
        grouped_chart_path=grouped_chart_path,
    )

    print("\nBenchmark complete.")
    print(f"Report: {report_path}")
    print(f"Latest report: {latest_dir / 'report.md'}")
    return 0


def validate_inputs(args: argparse.Namespace, runtime_path: Path, model_path: Path) -> None:
    if args.trials <= 0:
        raise BenchmarkError("--trials must be greater than zero.")
    if args.generations <= 0:
        raise BenchmarkError("--generations must be greater than zero.")
    if args.context_size < 2048:
        raise BenchmarkError("--context-size must be at least 2048.")
    if not runtime_path.exists():
        raise BenchmarkError(f"llama-server.exe not found: {runtime_path}")
    if not model_path.exists():
        raise BenchmarkError(f"Model file not found: {model_path}")
    if not UNITY_PROMPT_ASSET.exists():
        raise BenchmarkError(f"Planner prompt asset not found: {UNITY_PROMPT_ASSET}")


def prepare_run_directory() -> Path:
    ANALYSIS_ROOT.mkdir(parents=True, exist_ok=True)
    timestamp = datetime.now(timezone.utc).strftime("run_%Y%m%d_%H%M%S_utc")
    run_dir = ANALYSIS_ROOT / timestamp
    run_dir.mkdir(parents=True, exist_ok=False)
    return run_dir


def load_prompt_template() -> str:
    return UNITY_PROMPT_ASSET.read_text(encoding="utf-8")


def build_system_prompt(template: str) -> str:
    prompt = template.replace("{anchor_dict}", "{}")
    prompt = prompt.replace("{model_guidance}", build_model_guidance_text())
    prompt = prompt.replace("{available_models}", ", ".join(AVAILABLE_MODEL_TOKENS))
    prompt = prompt.replace("{default_model}", DEFAULT_MODEL_TOKEN)
    prompt += (
        "\n\nLOCAL RUNTIME CONSTRAINTS:\n"
        "28. Be concise to keep local inference fast, but do not collapse distinct beats.\n"
        "29. Keep sequenceSummary under 18 words and styleContext under 12 words.\n"
        "30. Keep each segment prompt under 12 words using compact model-friendly phrasing.\n"
        "31. Keep each transition prompt under 8 words.\n"
        "32. Do not omit required segments or transitions just to save tokens.\n"
        "33. Preserve each major beat from the user prompt as its own segment unless two beats are truly the same body action.\n"
        "34. Prefer null for unused anchors and avoid repeating anchors inside locomotion prompts.\n"
        "35. Emit minified JSON on a single line without indentation or extra whitespace."
    )
    return prompt


def build_model_guidance_text() -> str:
    return textwrap.dedent(
        """
        Allowed model values: T2M_GPT, MOMASK, MDM.
        - T2M_GPT: prefer for complex, uncommon, or high-amplitude whole-body actions with strong semantic content, such as forward rolls, handstands, cartwheels, kip-ups, vaults, dives, floor recovery, full turn-arounds, 180-degree turns, raising a hand and knocking, or other acrobatic or multi-phase contact beats.
          Do not use T2M_GPT as the default for plain walks, short idles, or routine object interaction when a cleaner model is available.
        - MOMASK: prefer as the default for clean, simple, common motions and fast iteration, such as walking, running, jogging, stepping, sitting down, standing up, reaching, pushing, pulling, waving, crouching, or other short everyday beats.
          MOMASK is usually the safest choice for routine locomotion or single-verb interaction segments, and it also fits segments where clean local structure matters.
        - MDM: prefer for smooth, natural continuity and nuanced or expressive motion, such as waiting, breathing, recovering, cautious movement, lingering idles, or softer bridge segments where motion flow matters more than raw speed.
          MDM is also the best fit for edit-centric motion, including temporal inpainting or upper-body-focused control when those capabilities are available.
        Choose the best model for each segment independently. Mixing models inside one plan is valid and often preferred.
        If uncertain: plain routine motion -> MOMASK, rare acrobatic, hand-raise-and-knock, full turn-around, or other multi-phase contact action -> T2M_GPT, smooth expressive continuity or edit-centric motion -> MDM.
        Do not force one model across the whole plan unless every segment genuinely belongs to the same motion regime.
        """
    ).strip()


def build_user_prompt(prompt: str) -> str:
    cleaned = prompt.strip()
    if not cleaned:
        raise BenchmarkError("Prompt must not be empty.")
    return f"USER PROMPT:\n{cleaned}"


def gather_environment_metadata(
    args: argparse.Namespace,
    runtime_path: Path,
    model_path: Path,
    configs: Sequence[BenchmarkConfig],
    max_token_budgets: Sequence[int],
) -> dict[str, Any]:
    prompt_bytes = UNITY_PROMPT_ASSET.read_bytes()
    model_size_bytes = model_path.stat().st_size if model_path.exists() else None
    environment = {
        "captured_at_utc": datetime.now(timezone.utc).isoformat(),
        "workspace_root": str(WORKSPACE_ROOT),
        "backend_root": str(BACKEND_ROOT),
        "platform": platform.platform(),
        "python_version": sys.version,
        "machine": platform.machine(),
        "processor": platform.processor(),
        "cpu_count": os.cpu_count(),
        "runtime_path": str(runtime_path),
        "model_path": str(model_path),
        "model_size_bytes": model_size_bytes,
        "planner_prompt_asset": str(UNITY_PROMPT_ASSET),
        "planner_prompt_sha256": hashlib.sha256(prompt_bytes).hexdigest(),
        "user_prompt": args.prompt,
        "alias": args.alias,
        "context_size": args.context_size,
        "trials": args.trials,
        "generations": args.generations,
        "port_base": args.port_base,
        "max_token_budgets": list(max_token_budgets),
        "configs": [
            {
                "slug": config.slug,
                "label": config.label,
                "preload_model": config.preload_model,
                "enable_cache": config.enable_cache,
            }
            for config in configs
        ],
        "nvidia_smi": try_run_command(["nvidia-smi", "--query-gpu=name,driver_version,memory.total", "--format=csv,noheader"]),
    }
    return environment


def try_run_command(command: Sequence[str]) -> str | None:
    try:
        result = subprocess.run(command, capture_output=True, text=True, timeout=15, check=False)
    except Exception:
        return None
    output = (result.stdout or result.stderr or "").strip()
    return output or None


def run_trial(
    config: BenchmarkConfig,
    trial_index: int,
    port: int,
    runtime_path: Path,
    model_path: Path,
    alias: str,
    context_size: int,
    generations: int,
    startup_timeout_seconds: float,
    request_timeout_seconds: float,
    max_token_budgets: Sequence[int],
    system_prompt: str,
    user_prompt: str,
    log_dir: Path,
) -> list[dict[str, Any]]:
    log_path = log_dir / f"{config.slug}_trial_{trial_index}.log"
    base_url = f"http://127.0.0.1:{port}/v1"
    command = build_server_command(
        runtime_path=runtime_path,
        model_path=model_path,
        alias=alias,
        port=port,
        context_size=context_size,
        enable_cache=config.enable_cache,
    )

    print(f"Trial {trial_index}: port={port}, preload={config.preload_model}, cache={config.enable_cache}")
    sys.stdout.flush()

    process, log_handle = start_server_process(command, runtime_path.parent, log_path)
    startup_to_ready_seconds = 0.0
    try:
        startup_started_at = time.perf_counter()
        wait_for_health(base_url, process, startup_timeout_seconds, log_path)
        startup_to_ready_seconds = time.perf_counter() - startup_started_at
        print(f"  Ready in {startup_to_ready_seconds:.2f}s")
        sys.stdout.flush()

        records: list[dict[str, Any]] = []
        for generation_index in range(1, generations + 1):
            result = run_decomposition_request(
                base_url=base_url,
                alias=alias,
                system_prompt=system_prompt,
                user_prompt=user_prompt,
                request_timeout_seconds=request_timeout_seconds,
                max_token_budgets=max_token_budgets,
            )
            end_to_end_seconds = result.elapsed_seconds
            startup_included = generation_index == 1 and not config.preload_model
            if startup_included:
                end_to_end_seconds += startup_to_ready_seconds

            record = {
                "config": config.slug,
                "config_label": config.label,
                "trial": trial_index,
                "generation_index": generation_index,
                "preload_model": config.preload_model,
                "enable_cache": config.enable_cache,
                "startup_to_ready_seconds": round(startup_to_ready_seconds, 6),
                "startup_included_in_end_to_end": startup_included,
                "request_only_seconds": round(result.elapsed_seconds, 6),
                "end_to_end_seconds": round(end_to_end_seconds, 6),
                "attempts": result.attempts,
                "max_tokens": result.max_tokens,
                "finish_reason": result.finish_reason,
                "segments_count": result.segments_count,
                "transitions_count": result.transitions_count,
                "created_anchors_count": result.created_anchors_count,
                "prompt_tokens": result.prompt_tokens,
                "completion_tokens": result.completion_tokens,
                "total_tokens": result.total_tokens,
                "response_bytes": len(result.raw_response_text.encode("utf-8")),
                "log_path": str(log_path),
            }
            records.append(record)
            print(
                f"  Generation {generation_index}: request={result.elapsed_seconds:.2f}s, "
                f"end_to_end={end_to_end_seconds:.2f}s, attempts={result.attempts}, max_tokens={result.max_tokens}"
            )
            sys.stdout.flush()

        return records
    finally:
        stop_server_process(process)
        log_handle.close()


def build_server_command(
    runtime_path: Path,
    model_path: Path,
    alias: str,
    port: int,
    context_size: int,
    enable_cache: bool,
) -> list[str]:
    command = [
        str(runtime_path),
        "-m",
        str(model_path),
        "--alias",
        alias,
        "--ctx-size",
        str(context_size),
        "--parallel",
        "1",
        "--host",
        "127.0.0.1",
        "--port",
        str(port),
        "--no-webui",
        "--jinja",
        "--reasoning",
        "off",
        "--reasoning-budget",
        "0",
        "--n-gpu-layers",
        "999",
        "--flash-attn",
        "auto",
    ]
    if (runtime_path.parent / "ggml-cuda.dll").exists():
        pass
    if enable_cache:
        command.extend(["--cache-prompt", "--cache-reuse", "256", "--cache-ram", "8192"])
    else:
        command.extend(["--no-cache-prompt", "--cache-ram", "0"])
    return command


def start_server_process(command: Sequence[str], working_directory: Path, log_path: Path) -> tuple[subprocess.Popen[str], Any]:
    creationflags = getattr(subprocess, "CREATE_NO_WINDOW", 0)
    log_handle = open(log_path, "w", encoding="utf-8")
    log_handle.write("COMMAND:\n")
    log_handle.write(" ".join(command))
    log_handle.write("\n\nOUTPUT:\n")
    log_handle.flush()
    process = subprocess.Popen(
        command,
        cwd=str(working_directory),
        stdout=log_handle,
        stderr=subprocess.STDOUT,
        text=True,
        creationflags=creationflags,
    )
    return process, log_handle


def stop_server_process(process: subprocess.Popen[str]) -> None:
    if process.poll() is not None:
        return
    try:
        process.terminate()
        process.wait(timeout=10)
    except Exception:
        try:
            process.kill()
            process.wait(timeout=10)
        except Exception:
            pass


def wait_for_health(base_url: str, process: subprocess.Popen[str], timeout_seconds: float, log_path: Path) -> None:
    deadline = time.perf_counter() + timeout_seconds
    health_url = f"{base_url}/health"
    last_error = ""
    while time.perf_counter() < deadline:
        if process.poll() is not None:
            raise BenchmarkError(
                f"llama-server exited before readiness. Log tail:\n{read_log_tail(log_path)}"
            )
        try:
            status_code, response_text = http_get(health_url, timeout_seconds=5.0)
            if status_code == 200:
                return
            last_error = f"{status_code} {response_text.strip()}"
        except Exception as exc:
            last_error = str(exc)
        time.sleep(1.5)
    raise BenchmarkError(
        f"Timed out waiting for {health_url}. Last error: {last_error}\nLog tail:\n{read_log_tail(log_path)}"
    )


def read_log_tail(log_path: Path, max_lines: int = 40) -> str:
    if not log_path.exists():
        return "<log file missing>"
    lines = log_path.read_text(encoding="utf-8", errors="replace").splitlines()
    return "\n".join(lines[-max_lines:])


def run_decomposition_request(
    base_url: str,
    alias: str,
    system_prompt: str,
    user_prompt: str,
    request_timeout_seconds: float,
    max_token_budgets: Sequence[int],
) -> RequestResult:
    started_at = time.perf_counter()
    attempts = 0
    last_error: str | None = None

    for budget_index, max_tokens in enumerate(max_token_budgets):
        response_text = ""
        finish_reason = ""
        body = build_chat_completion_request(
            alias=alias,
            system_prompt=system_prompt,
            user_prompt=user_prompt,
            max_tokens=max_tokens,
            use_schema=True,
        )
        attempts += 1
        status_code, response_text = http_post_json(
            f"{base_url}/chat/completions",
            body,
            timeout_seconds=request_timeout_seconds,
        )

        if status_code >= 400 and should_retry_without_schema(status_code, response_text):
            body = build_chat_completion_request(
                alias=alias,
                system_prompt=system_prompt,
                user_prompt=user_prompt,
                max_tokens=max_tokens,
                use_schema=False,
            )
            attempts += 1
            status_code, response_text = http_post_json(
                f"{base_url}/chat/completions",
                body,
                timeout_seconds=request_timeout_seconds,
            )

        if status_code >= 400:
            raise BenchmarkError(f"LLM request failed: {status_code}\n{response_text}")

        try:
            completion = json.loads(response_text)
        except json.JSONDecodeError as exc:
            raise BenchmarkError(f"Could not parse response envelope: {exc}\n{response_text}") from exc

        error_payload = completion.get("error")
        if isinstance(error_payload, dict) and error_payload.get("message"):
            raise BenchmarkError(f"LLM API error: {error_payload['message']}")

        choices = completion.get("choices") or []
        if not choices:
            raise BenchmarkError(f"LLM returned no choices.\n{response_text}")

        message = choices[0].get("message") or {}
        content = message.get("content") or ""
        finish_reason = str(choices[0].get("finish_reason") or "")
        if not content.strip():
            raise BenchmarkError("LLM returned an empty completion content block.")

        try:
            plan = json.loads(extract_json_object(content))
        except json.JSONDecodeError as exc:
            if can_retry_truncated_plan(budget_index, len(max_token_budgets), finish_reason, content):
                last_error = f"Plan JSON truncated at max_tokens={max_tokens}; retrying with larger budget."
                continue
            raise BenchmarkError(f"Could not parse planner JSON: {exc}\n{content}") from exc

        segments = plan.get("segments")
        if not isinstance(segments, list) or not segments:
            if can_retry_truncated_plan(budget_index, len(max_token_budgets), finish_reason, content):
                last_error = f"Planner returned incomplete plan at max_tokens={max_tokens}; retrying with larger budget."
                continue
            raise BenchmarkError(f"Planner returned no segments.\n{content}")

        transitions = plan.get("transitions") if isinstance(plan.get("transitions"), list) else []
        created_anchors = plan.get("createdAnchors") if isinstance(plan.get("createdAnchors"), list) else []
        usage = completion.get("usage") or {}

        return RequestResult(
            elapsed_seconds=time.perf_counter() - started_at,
            attempts=attempts,
            max_tokens=max_tokens,
            finish_reason=finish_reason,
            segments_count=len(segments),
            transitions_count=len(transitions),
            created_anchors_count=len(created_anchors),
            prompt_tokens=coerce_optional_int(usage.get("prompt_tokens")),
            completion_tokens=coerce_optional_int(usage.get("completion_tokens")),
            total_tokens=coerce_optional_int(usage.get("total_tokens")),
            raw_response_text=response_text,
        )

    raise BenchmarkError(last_error or "Planner did not return a valid plan.")


def coerce_optional_int(value: Any) -> int | None:
    if value is None or value == "":
        return None
    try:
        return int(value)
    except Exception:
        return None


def extract_json_object(content: str) -> str:
    start = content.find("{")
    end = content.rfind("}")
    if start < 0 or end < 0 or end < start:
        raise json.JSONDecodeError("No JSON object detected", content, 0)
    return content[start : end + 1]


def can_retry_truncated_plan(budget_index: int, budget_count: int, finish_reason: str, content: str) -> bool:
    if budget_index >= budget_count - 1:
        return False
    normalized_finish_reason = (finish_reason or "").strip().lower()
    if normalized_finish_reason in {"length", "max_tokens"}:
        return True
    return not content.strip().endswith("}")


def should_retry_without_schema(status_code: int, response_text: str) -> bool:
    if status_code not in {400, 404, 415, 422}:
        return False
    lowered = response_text.lower()
    return "response_format" in lowered or "json_schema" in lowered or "schema" in lowered


def build_chat_completion_request(
    alias: str,
    system_prompt: str,
    user_prompt: str,
    max_tokens: int,
    use_schema: bool,
) -> dict[str, Any]:
    payload: dict[str, Any] = {
        "model": alias,
        "messages": [
            {"role": "system", "content": system_prompt},
            {"role": "user", "content": user_prompt},
        ],
        "temperature": 0.1,
        "max_tokens": max_tokens,
        "response_format": build_response_format(use_schema),
        "reasoning_format": "none",
        "thinking_budget_tokens": 0,
        "chat_template_kwargs": {"enable_thinking": False},
    }
    return payload


def build_response_format(use_schema: bool) -> dict[str, Any]:
    if not use_schema:
        return {"type": "json_object"}
    return {"type": "json_object", "schema": build_plan_schema()}


def build_plan_schema() -> dict[str, Any]:
    return {
        "type": "object",
        "properties": {
            "sequenceSummary": {"type": "string"},
            "styleContext": {"type": "string"},
            "segments": {
                "type": "array",
                "items": {
                    "type": "object",
                    "properties": {
                        "id": {"type": "integer"},
                        "type": {"type": "string", "enum": ["LOCOMOTION", "INTERACTION", "IDLE"]},
                        "model": {"type": "string", "enum": AVAILABLE_MODEL_TOKENS},
                        "prompt": {"type": "string"},
                        "durationHintSeconds": {"type": "number"},
                        "anchorStart": {"type": ["string", "null"]},
                        "anchorEnd": {"type": ["string", "null"]},
                        "anchorStay": {"type": ["string", "null"]},
                    },
                    "required": ["id", "type", "model", "prompt", "durationHintSeconds"],
                },
            },
            "transitions": {
                "type": "array",
                "items": {
                    "type": "object",
                    "properties": {
                        "afterSegmentId": {"type": "integer"},
                        "prompt": {"type": "string"},
                        "durationHintSeconds": {"type": "number"},
                    },
                    "required": ["afterSegmentId", "prompt", "durationHintSeconds"],
                },
            },
            "createdAnchors": {
                "type": "array",
                "items": {
                    "type": "object",
                    "properties": {
                        "name": {"type": "string"},
                        "position": {"type": "array", "items": {"type": "number"}},
                        "approachDirection": {"type": "array", "items": {"type": "number"}},
                    },
                    "required": ["name", "position", "approachDirection"],
                },
            },
        },
        "required": ["sequenceSummary", "styleContext", "segments", "transitions", "createdAnchors"],
    }


def http_get(url: str, timeout_seconds: float) -> tuple[int, str]:
    request = urllib.request.Request(url, headers={"Accept": "application/json"}, method="GET")
    try:
        with urllib.request.urlopen(request, timeout=timeout_seconds) as response:
            return response.getcode(), response.read().decode("utf-8", errors="replace")
    except urllib.error.HTTPError as exc:
        return exc.code, exc.read().decode("utf-8", errors="replace")


def http_post_json(url: str, payload: dict[str, Any], timeout_seconds: float) -> tuple[int, str]:
    data = json.dumps(payload).encode("utf-8")
    request = urllib.request.Request(
        url,
        data=data,
        headers={"Content-Type": "application/json", "Accept": "application/json"},
        method="POST",
    )
    try:
        with urllib.request.urlopen(request, timeout=timeout_seconds) as response:
            return response.getcode(), response.read().decode("utf-8", errors="replace")
    except urllib.error.HTTPError as exc:
        return exc.code, exc.read().decode("utf-8", errors="replace")


def build_generation_summary(records: Sequence[dict[str, Any]]) -> list[dict[str, Any]]:
    grouped: dict[tuple[str, int], list[dict[str, Any]]] = {}
    for record in records:
        key = (str(record["config"]), int(record["generation_index"]))
        grouped.setdefault(key, []).append(record)

    summary_rows: list[dict[str, Any]] = []
    for (config_slug, generation_index), group in sorted(grouped.items(), key=lambda item: (config_sort_key(item[0][0]), item[0][1])):
        summary_rows.append(
            {
                "config": config_slug,
                "config_label": group[0]["config_label"],
                "generation_index": generation_index,
                "sample_count": len(group),
                "request_only_mean_seconds": round(mean_of(group, "request_only_seconds"), 6),
                "request_only_stdev_seconds": round(stdev_of(group, "request_only_seconds"), 6),
                "end_to_end_mean_seconds": round(mean_of(group, "end_to_end_seconds"), 6),
                "end_to_end_stdev_seconds": round(stdev_of(group, "end_to_end_seconds"), 6),
                "attempts_mean": round(mean_of(group, "attempts"), 6),
                "max_tokens_mean": round(mean_of(group, "max_tokens"), 6),
                "segments_mean": round(mean_of(group, "segments_count"), 6),
                "transitions_mean": round(mean_of(group, "transitions_count"), 6),
                "prompt_tokens_mean": round(mean_of(group, "prompt_tokens"), 6),
                "completion_tokens_mean": round(mean_of(group, "completion_tokens"), 6),
                "total_tokens_mean": round(mean_of(group, "total_tokens"), 6),
            }
        )
    return summary_rows


def build_overview_summary(records: Sequence[dict[str, Any]]) -> list[dict[str, Any]]:
    grouped: dict[str, list[dict[str, Any]]] = {}
    for record in records:
        grouped.setdefault(str(record["config"]), []).append(record)

    overview_rows: list[dict[str, Any]] = []
    for config_slug, group in sorted(grouped.items(), key=lambda item: config_sort_key(item[0])):
        startup_by_trial = dedupe_trial_values(group, "startup_to_ready_seconds")
        first_generation = [record for record in group if int(record["generation_index"]) == 1]
        steady_state = [record for record in group if int(record["generation_index"]) > 1]
        overview_rows.append(
            {
                "config": config_slug,
                "config_label": group[0]["config_label"],
                "preload_model": group[0]["preload_model"],
                "enable_cache": group[0]["enable_cache"],
                "trial_count": len(startup_by_trial),
                "startup_mean_seconds": round(mean_from_values(startup_by_trial), 6),
                "startup_stdev_seconds": round(stdev_from_values(startup_by_trial), 6),
                "first_request_mean_seconds": round(mean_of(first_generation, "request_only_seconds"), 6),
                "first_request_stdev_seconds": round(stdev_of(first_generation, "request_only_seconds"), 6),
                "first_end_to_end_mean_seconds": round(mean_of(first_generation, "end_to_end_seconds"), 6),
                "first_end_to_end_stdev_seconds": round(stdev_of(first_generation, "end_to_end_seconds"), 6),
                "steady_request_mean_seconds": round(mean_of(steady_state, "request_only_seconds"), 6),
                "steady_request_stdev_seconds": round(stdev_of(steady_state, "request_only_seconds"), 6),
                "steady_end_to_end_mean_seconds": round(mean_of(steady_state, "end_to_end_seconds"), 6),
                "steady_end_to_end_stdev_seconds": round(stdev_of(steady_state, "end_to_end_seconds"), 6),
                "first_to_steady_end_to_end_ratio": round(
                    safe_ratio(mean_of(first_generation, "end_to_end_seconds"), mean_of(steady_state, "end_to_end_seconds")),
                    6,
                ),
            }
        )
    return overview_rows


def build_summary_payload(
    environment: dict[str, Any],
    records: Sequence[dict[str, Any]],
    summary_by_generation: Sequence[dict[str, Any]],
    overview_summary: Sequence[dict[str, Any]],
) -> dict[str, Any]:
    return {
        "environment": environment,
        "record_count": len(records),
        "records": list(records),
        "summary_by_generation": list(summary_by_generation),
        "summary_overview": list(overview_summary),
    }


def mean_of(rows: Sequence[dict[str, Any]], key: str) -> float:
    values = [float(row[key]) for row in rows if row.get(key) not in (None, "")]
    return mean_from_values(values)


def stdev_of(rows: Sequence[dict[str, Any]], key: str) -> float:
    values = [float(row[key]) for row in rows if row.get(key) not in (None, "")]
    return stdev_from_values(values)


def mean_from_values(values: Sequence[float]) -> float:
    if not values:
        return 0.0
    return float(statistics.fmean(values))


def stdev_from_values(values: Sequence[float]) -> float:
    if len(values) < 2:
        return 0.0
    return float(statistics.stdev(values))


def dedupe_trial_values(records: Sequence[dict[str, Any]], key: str) -> list[float]:
    values_by_trial: dict[int, float] = {}
    for record in records:
        trial = int(record["trial"])
        values_by_trial.setdefault(trial, float(record[key]))
    return [values_by_trial[trial] for trial in sorted(values_by_trial)]


def safe_ratio(numerator: float, denominator: float) -> float:
    if denominator <= 0:
        return 0.0
    return numerator / denominator


def config_sort_key(config_slug: str) -> int:
    for index, config in enumerate(CONFIGS):
        if config.slug == config_slug:
            return index
    return len(CONFIGS)


def write_csv(path: Path, rows: Sequence[dict[str, Any]]) -> None:
    if not rows:
        path.write_text("", encoding="utf-8")
        return
    fieldnames = list(rows[0].keys())
    with open(path, "w", encoding="utf-8", newline="") as handle:
        writer = csv.DictWriter(handle, fieldnames=fieldnames)
        writer.writeheader()
        writer.writerows(rows)


def build_chart_series(summary_by_generation: Sequence[dict[str, Any]], value_key: str) -> list[dict[str, Any]]:
    series: list[dict[str, Any]] = []
    by_config: dict[str, list[dict[str, Any]]] = {}
    for row in summary_by_generation:
        by_config.setdefault(str(row["config"]), []).append(row)
    for config in CONFIGS:
        rows = sorted(by_config.get(config.slug, []), key=lambda row: int(row["generation_index"]))
        if not rows:
            continue
        series.append(
            {
                "label": config.label,
                "color": COLOR_BY_CONFIG[config.slug],
                "points": [(int(row["generation_index"]), float(row[value_key])) for row in rows],
            }
        )
    return series


def build_grouped_bar_series(overview_summary: Sequence[dict[str, Any]]) -> list[dict[str, Any]]:
    bars: list[dict[str, Any]] = []
    for config in CONFIGS:
        row = next((item for item in overview_summary if item["config"] == config.slug), None)
        if row is None:
            continue
        bars.append(
            {
                "label": config.label,
                "color": COLOR_BY_CONFIG[config.slug],
                "first": float(row["first_end_to_end_mean_seconds"]),
                "steady": float(row["steady_end_to_end_mean_seconds"]),
            }
        )
    return bars


def render_line_chart_svg(
    output_path: Path,
    title: str,
    x_label: str,
    y_label: str,
    series: Sequence[dict[str, Any]],
) -> None:
    width = 960
    height = 560
    margin_left = 90
    margin_right = 30
    margin_top = 70
    margin_bottom = 80
    plot_width = width - margin_left - margin_right
    plot_height = height - margin_top - margin_bottom

    x_values = [point[0] for item in series for point in item["points"]]
    y_values = [point[1] for item in series for point in item["points"]]
    if not x_values or not y_values:
        raise BenchmarkError(f"No chart data available for {output_path.name}.")

    min_x = min(x_values)
    max_x = max(x_values)
    max_y = max(y_values)
    padded_max_y = max_y * 1.1 if max_y > 0 else 1.0

    def map_x(value: float) -> float:
        if max_x == min_x:
            return margin_left + plot_width / 2.0
        return margin_left + (value - min_x) / (max_x - min_x) * plot_width

    def map_y(value: float) -> float:
        return margin_top + plot_height - (value / padded_max_y) * plot_height

    y_ticks = choose_ticks(0.0, padded_max_y, 6)
    x_ticks = sorted(set(x_values))

    parts = [
        f"<svg xmlns='http://www.w3.org/2000/svg' width='{width}' height='{height}' viewBox='0 0 {width} {height}'>",
        "<rect width='100%' height='100%' fill='#fffdf8' />",
        f"<text x='{width / 2:.1f}' y='34' text-anchor='middle' font-family='Segoe UI, Arial, sans-serif' font-size='24' fill='#1f1f1f'>{escape_svg(title)}</text>",
    ]

    for tick in y_ticks:
        y = map_y(tick)
        parts.append(f"<line x1='{margin_left}' y1='{y:.2f}' x2='{width - margin_right}' y2='{y:.2f}' stroke='#ddd6c8' stroke-width='1' />")
        parts.append(f"<text x='{margin_left - 12}' y='{y + 4:.2f}' text-anchor='end' font-family='Segoe UI, Arial, sans-serif' font-size='13' fill='#4a4a4a'>{tick:.1f}</text>")

    for tick in x_ticks:
        x = map_x(tick)
        parts.append(f"<line x1='{x:.2f}' y1='{margin_top}' x2='{x:.2f}' y2='{height - margin_bottom}' stroke='#f0ece2' stroke-width='1' />")
        parts.append(f"<text x='{x:.2f}' y='{height - margin_bottom + 24}' text-anchor='middle' font-family='Segoe UI, Arial, sans-serif' font-size='13' fill='#4a4a4a'>{tick}</text>")

    parts.append(f"<line x1='{margin_left}' y1='{height - margin_bottom}' x2='{width - margin_right}' y2='{height - margin_bottom}' stroke='#333' stroke-width='1.5' />")
    parts.append(f"<line x1='{margin_left}' y1='{margin_top}' x2='{margin_left}' y2='{height - margin_bottom}' stroke='#333' stroke-width='1.5' />")

    legend_x = margin_left
    legend_y = height - 28
    for index, item in enumerate(series):
        offset_x = legend_x + index * 220
        parts.append(f"<line x1='{offset_x}' y1='{legend_y}' x2='{offset_x + 26}' y2='{legend_y}' stroke='{item['color']}' stroke-width='4' />")
        parts.append(f"<circle cx='{offset_x + 13}' cy='{legend_y}' r='4' fill='{item['color']}' />")
        parts.append(f"<text x='{offset_x + 36}' y='{legend_y + 5}' font-family='Segoe UI, Arial, sans-serif' font-size='13' fill='#2e2e2e'>{escape_svg(item['label'])}</text>")

    parts.append(
        f"<text x='{width / 2:.1f}' y='{height - 12}' text-anchor='middle' font-family='Segoe UI, Arial, sans-serif' font-size='15' fill='#2e2e2e'>{escape_svg(x_label)}</text>"
    )
    parts.append(
        f"<text x='24' y='{height / 2:.1f}' text-anchor='middle' font-family='Segoe UI, Arial, sans-serif' font-size='15' fill='#2e2e2e' transform='rotate(-90 24 {height / 2:.1f})'>{escape_svg(y_label)}</text>"
    )

    for item in series:
        points_attr = " ".join(f"{map_x(x):.2f},{map_y(y):.2f}" for x, y in item["points"])
        parts.append(f"<polyline fill='none' stroke='{item['color']}' stroke-width='3.5' points='{points_attr}' />")
        for x_value, y_value in item["points"]:
            x = map_x(x_value)
            y = map_y(y_value)
            parts.append(f"<circle cx='{x:.2f}' cy='{y:.2f}' r='5' fill='{item['color']}' stroke='#fffdf8' stroke-width='2' />")

    parts.append("</svg>")
    output_path.write_text("\n".join(parts), encoding="utf-8")


def render_grouped_bar_chart_svg(
    output_path: Path,
    title: str,
    y_label: str,
    bars: Sequence[dict[str, Any]],
) -> None:
    width = 960
    height = 560
    margin_left = 90
    margin_right = 30
    margin_top = 70
    margin_bottom = 110
    plot_width = width - margin_left - margin_right
    plot_height = height - margin_top - margin_bottom

    max_value = max((max(item["first"], item["steady"]) for item in bars), default=1.0)
    padded_max = max_value * 1.1 if max_value > 0 else 1.0
    group_width = plot_width / max(len(bars), 1)
    bar_width = min(48.0, group_width * 0.28)

    def map_y(value: float) -> float:
        return margin_top + plot_height - (value / padded_max) * plot_height

    y_ticks = choose_ticks(0.0, padded_max, 6)
    parts = [
        f"<svg xmlns='http://www.w3.org/2000/svg' width='{width}' height='{height}' viewBox='0 0 {width} {height}'>",
        "<rect width='100%' height='100%' fill='#fffdf8' />",
        f"<text x='{width / 2:.1f}' y='34' text-anchor='middle' font-family='Segoe UI, Arial, sans-serif' font-size='24' fill='#1f1f1f'>{escape_svg(title)}</text>",
    ]

    for tick in y_ticks:
        y = map_y(tick)
        parts.append(f"<line x1='{margin_left}' y1='{y:.2f}' x2='{width - margin_right}' y2='{y:.2f}' stroke='#ddd6c8' stroke-width='1' />")
        parts.append(f"<text x='{margin_left - 12}' y='{y + 4:.2f}' text-anchor='end' font-family='Segoe UI, Arial, sans-serif' font-size='13' fill='#4a4a4a'>{tick:.1f}</text>")

    parts.append(f"<line x1='{margin_left}' y1='{height - margin_bottom}' x2='{width - margin_right}' y2='{height - margin_bottom}' stroke='#333' stroke-width='1.5' />")
    parts.append(f"<line x1='{margin_left}' y1='{margin_top}' x2='{margin_left}' y2='{height - margin_bottom}' stroke='#333' stroke-width='1.5' />")
    parts.append(
        f"<text x='24' y='{height / 2:.1f}' text-anchor='middle' font-family='Segoe UI, Arial, sans-serif' font-size='15' fill='#2e2e2e' transform='rotate(-90 24 {height / 2:.1f})'>{escape_svg(y_label)}</text>"
    )

    legend_y = height - 32
    parts.append(f"<rect x='{margin_left}' y='{legend_y - 12}' width='18' height='18' fill='#4f6d7a' rx='2' />")
    parts.append(f"<text x='{margin_left + 28}' y='{legend_y + 2}' font-family='Segoe UI, Arial, sans-serif' font-size='13' fill='#2e2e2e'>Generation 1 end-to-end</text>")
    parts.append(f"<rect x='{margin_left + 230}' y='{legend_y - 12}' width='18' height='18' fill='#d08c60' rx='2' />")
    parts.append(f"<text x='{margin_left + 258}' y='{legend_y + 2}' font-family='Segoe UI, Arial, sans-serif' font-size='13' fill='#2e2e2e'>Generations 2+ end-to-end mean</text>")

    for index, item in enumerate(bars):
        group_left = margin_left + index * group_width + group_width * 0.2
        first_x = group_left
        steady_x = group_left + bar_width + 12
        first_height = (item["first"] / padded_max) * plot_height
        steady_height = (item["steady"] / padded_max) * plot_height
        first_y = height - margin_bottom - first_height
        steady_y = height - margin_bottom - steady_height
        parts.append(f"<rect x='{first_x:.2f}' y='{first_y:.2f}' width='{bar_width:.2f}' height='{first_height:.2f}' fill='#4f6d7a' rx='3' />")
        parts.append(f"<rect x='{steady_x:.2f}' y='{steady_y:.2f}' width='{bar_width:.2f}' height='{steady_height:.2f}' fill='#d08c60' rx='3' />")
        parts.append(f"<text x='{first_x + bar_width / 2:.2f}' y='{first_y - 8:.2f}' text-anchor='middle' font-family='Segoe UI, Arial, sans-serif' font-size='12' fill='#2e2e2e'>{item['first']:.2f}</text>")
        parts.append(f"<text x='{steady_x + bar_width / 2:.2f}' y='{steady_y - 8:.2f}' text-anchor='middle' font-family='Segoe UI, Arial, sans-serif' font-size='12' fill='#2e2e2e'>{item['steady']:.2f}</text>")
        parts.append(
            f"<text x='{group_left + bar_width + 6:.2f}' y='{height - margin_bottom + 26}' text-anchor='middle' font-family='Segoe UI, Arial, sans-serif' font-size='13' fill='#2e2e2e'>{escape_svg(item['label'])}</text>"
        )

    parts.append("</svg>")
    output_path.write_text("\n".join(parts), encoding="utf-8")


def choose_ticks(min_value: float, max_value: float, target_count: int) -> list[float]:
    if max_value <= min_value:
        return [min_value]
    raw_step = (max_value - min_value) / max(target_count - 1, 1)
    magnitude = 10 ** math.floor(math.log10(raw_step)) if raw_step > 0 else 1
    normalized = raw_step / magnitude
    if normalized <= 1:
        nice = 1
    elif normalized <= 2:
        nice = 2
    elif normalized <= 5:
        nice = 5
    else:
        nice = 10
    step = nice * magnitude
    tick_count = int(math.ceil(max_value / step))
    return [index * step for index in range(tick_count + 1)]


def escape_svg(value: Any) -> str:
    return html.escape(str(value), quote=True)


def build_report_markdown(
    environment: dict[str, Any],
    records: Sequence[dict[str, Any]],
    summary_by_generation: Sequence[dict[str, Any]],
    overview_summary: Sequence[dict[str, Any]],
    end_to_end_chart_name: str,
    request_chart_name: str,
    grouped_chart_name: str,
) -> str:
    first_generation_table = build_generation_matrix(summary_by_generation, "end_to_end_mean_seconds")
    request_only_table = build_generation_matrix(summary_by_generation, "request_only_mean_seconds")
    overview_rows = []
    for row in overview_summary:
        overview_rows.append(
            [
                row["config_label"],
                bool_to_word(bool(row["preload_model"])),
                bool_to_word(bool(row["enable_cache"])),
                f"{float(row['startup_mean_seconds']):.2f}",
                f"{float(row['first_end_to_end_mean_seconds']):.2f}",
                f"{float(row['steady_end_to_end_mean_seconds']):.2f}",
                f"{float(row['steady_request_mean_seconds']):.2f}",
                f"{float(row['first_to_steady_end_to_end_ratio']):.2f}x",
            ]
        )

    findings = build_findings(overview_summary)
    report = []
    report.append("# Local Planner Decomposition Benchmark")
    report.append("")
    report.append("## Question")
    report.append("")
    report.append(
        "Measure how MotionGen's local Gemma-based composition planner behaves across repeated decomposition requests when run with four backend-only configurations: no optimisations, preload only, KV cache only, and preload plus KV cache."
    )
    report.append("")
    report.append("## Method")
    report.append("")
    report.append(f"- Planner prompt source: `{UNITY_PROMPT_ASSET}`")
    report.append(f"- User prompt benchmarked: `{environment['user_prompt']}`")
    report.append(f"- Trials per configuration: {environment['trials']}")
    report.append(f"- Sequential generations per trial: {environment['generations']}")
    report.append(f"- Runtime: `{environment['runtime_path']}`")
    report.append(f"- Model: `{environment['model_path']}`")
    report.append(f"- Context size: {environment['context_size']}")
    report.append(f"- Max token retry budgets: {', '.join(str(value) for value in environment['max_token_budgets'])}")
    report.append("- Preload in this benchmark means the model is already loaded and healthy before the measured request sequence starts.")
    report.append("- KV cache in this benchmark means `llama-server` prompt caching is enabled with `--cache-prompt --cache-reuse 256`.")
    report.append("- The current Unity background preload is slightly more aggressive than this isolated preload factor because it also issues a small chat warm-up request after `/v1/health` becomes ready.")
    if environment.get("nvidia_smi"):
        report.append(f"- GPU snapshot: `{environment['nvidia_smi']}`")
    report.append("")
    report.append("## Key Findings")
    report.append("")
    for finding in findings:
        report.append(f"- {finding}")
    report.append("")
    report.append("## Overview")
    report.append("")
    report.append(
        render_markdown_table(
            [
                "Configuration",
                "Preloaded",
                "KV cache",
                "Startup mean (s)",
                "Generation 1 end-to-end mean (s)",
                "Generations 2+ end-to-end mean (s)",
                "Generations 2+ request mean (s)",
                "Generation 1 / steady ratio",
            ],
            overview_rows,
        )
    )
    report.append("")
    report.append("## Graphs")
    report.append("")
    report.append(f"![End-to-end decomposition latency by generation]({end_to_end_chart_name})")
    report.append("")
    report.append(f"![Request-only decomposition latency by generation]({request_chart_name})")
    report.append("")
    report.append(f"![First request vs steady-state latency]({grouped_chart_name})")
    report.append("")
    report.append("## Mean End-to-End Latency by Generation")
    report.append("")
    report.append(first_generation_table)
    report.append("")
    report.append("## Mean Request-Only Latency by Generation")
    report.append("")
    report.append(request_only_table)
    report.append("")
    report.append("## Artefacts")
    report.append("")
    report.append(f"- Raw records: `raw_records.csv` ({len(records)} rows)")
    report.append("- Per-generation summary: `summary_by_generation.csv`")
    report.append("- Overview summary: `summary_overview.csv`")
    report.append("- Machine-readable bundle: `summary.json`")
    return "\n".join(report) + "\n"


def build_findings(overview_summary: Sequence[dict[str, Any]]) -> list[str]:
    if not overview_summary:
        return ["No results available."]
    baseline = next((row for row in overview_summary if row["config"] == "no_optimisations"), None)
    best_first = min(overview_summary, key=lambda row: float(row["first_end_to_end_mean_seconds"]))
    best_steady = min(overview_summary, key=lambda row: float(row["steady_request_mean_seconds"]))
    findings = [
        f"The fastest first user-visible decomposition path was {best_first['config_label']} at {float(best_first['first_end_to_end_mean_seconds']):.2f}s mean end-to-end for generation 1.",
        f"The fastest steady-state request path was {best_steady['config_label']} at {float(best_steady['steady_request_mean_seconds']):.2f}s mean request-only latency across generations 2+.",
    ]
    if baseline is not None:
        for candidate in overview_summary:
            if candidate["config"] == baseline["config"]:
                continue
            baseline_first = float(baseline["first_end_to_end_mean_seconds"])
            baseline_steady = float(baseline["steady_request_mean_seconds"])
            candidate_first = float(candidate["first_end_to_end_mean_seconds"])
            candidate_steady = float(candidate["steady_request_mean_seconds"])
            findings.append(
                f"Compared with {baseline['config_label']}, {candidate['config_label']} changed generation 1 end-to-end latency by {format_percent_delta(baseline_first, candidate_first)} and steady-state request latency by {format_percent_delta(baseline_steady, candidate_steady)}."
            )
    return findings


def format_percent_delta(baseline_value: float, candidate_value: float) -> str:
    if baseline_value <= 0:
        return "n/a"
    delta = ((candidate_value - baseline_value) / baseline_value) * 100.0
    if delta < 0:
        return f"{abs(delta):.1f}% faster"
    if delta > 0:
        return f"{delta:.1f}% slower"
    return "no change"


def build_generation_matrix(summary_by_generation: Sequence[dict[str, Any]], value_key: str) -> str:
    generations = sorted({int(row["generation_index"]) for row in summary_by_generation})
    selected_configs = [config for config in CONFIGS if any(row["config"] == config.slug for row in summary_by_generation)]
    headers = ["Generation"] + [config.label for config in selected_configs]
    rows: list[list[str]] = []
    for generation in generations:
        row = [str(generation)]
        for config in selected_configs:
            value = next(
                (float(item[value_key]) for item in summary_by_generation if item["config"] == config.slug and int(item["generation_index"]) == generation),
                None,
            )
            row.append("-" if value is None else f"{value:.2f}")
        rows.append(row)
    return render_markdown_table(headers, rows)


def render_markdown_table(headers: Sequence[str], rows: Sequence[Sequence[Any]]) -> str:
    lines = ["| " + " | ".join(str(header) for header in headers) + " |"]
    lines.append("| " + " | ".join("---" for _ in headers) + " |")
    for row in rows:
        lines.append("| " + " | ".join(str(cell) for cell in row) + " |")
    return "\n".join(lines)


def bool_to_word(value: bool) -> str:
    return "Yes" if value else "No"


def copy_latest_artifacts(
    latest_dir: Path,
    run_dir: Path,
    raw_csv_path: Path,
    generation_csv_path: Path,
    overview_csv_path: Path,
    summary_json_path: Path,
    report_path: Path,
    end_to_end_chart_path: Path,
    request_chart_path: Path,
    grouped_chart_path: Path,
) -> None:
    latest_files = {
        raw_csv_path: latest_dir / "raw_records.csv",
        generation_csv_path: latest_dir / "summary_by_generation.csv",
        overview_csv_path: latest_dir / "summary_overview.csv",
        summary_json_path: latest_dir / "summary.json",
        report_path: latest_dir / "report.md",
        end_to_end_chart_path: latest_dir / end_to_end_chart_path.name,
        request_chart_path: latest_dir / request_chart_path.name,
        grouped_chart_path: latest_dir / grouped_chart_path.name,
    }
    for source, destination in latest_files.items():
        shutil.copy2(source, destination)
    (latest_dir / "latest_run.txt").write_text(str(run_dir), encoding="utf-8")


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except BenchmarkError as exc:
        print(f"ERROR: {exc}", file=sys.stderr)
        raise SystemExit(1)