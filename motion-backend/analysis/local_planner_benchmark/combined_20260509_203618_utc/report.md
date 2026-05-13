# Local Planner Decomposition Benchmark

## Question

Measure how MotionGen's local Gemma-based composition planner behaves across repeated decomposition requests when run with four backend-only configurations: no optimisations, preload only, KV cache only, and preload plus KV cache.

## Method

- Planner prompt source: `L:\Coding\University\Dissertation\Dissertation Plugin Playground\Assets\MotionGen\Editor\MotionGenCompositionPlannerPrompt.txt`
- User prompt benchmarked: `A person walks forward, turns around, raises a hand and knocks, steps back, waits briefly, then walks forward and sits down.`
- Trials per configuration: 2
- Sequential generations per trial: 3
- Runtime: `L:\Coding\University\Dissertation\motion-backend\tools\local-llm\runtime\llama-server.exe`
- Model: `L:\Coding\University\Dissertation\motion-backend\tools\local-llm\models\gemma-4-E2B-it-Q4_K_M.gguf`
- Context size: 8192
- Max token retry budgets: 896, 1280, 1792
- Preload in this benchmark means the model is already loaded and healthy before the measured request sequence starts.
- KV cache in this benchmark means `llama-server` prompt caching is enabled with `--cache-prompt --cache-reuse 256`.
- The current Unity background preload is slightly more aggressive than this isolated preload factor because it also issues a small chat warm-up request after `/v1/health` becomes ready.

## Key Findings

- The fastest first user-visible decomposition path was Preload + KV cache at 124.47s mean end-to-end for generation 1.
- The fastest steady-state request path was KV cache only at 60.53s mean request-only latency across generations 2+.
- Compared with No optimisations, Preload only changed generation 1 end-to-end latency by 13.6% faster and steady-state request latency by 5.7% faster.
- Compared with No optimisations, KV cache only changed generation 1 end-to-end latency by 9.4% faster and steady-state request latency by 53.7% faster.
- Compared with No optimisations, Preload + KV cache changed generation 1 end-to-end latency by 16.0% faster and steady-state request latency by 53.4% faster.

## Overview

| Configuration | Preloaded | KV cache | Startup mean (s) | Generation 1 end-to-end mean (s) | Generations 2+ end-to-end mean (s) | Generations 2+ request mean (s) | Generation 1 / steady ratio |
| --- | --- | --- | --- | --- | --- | --- | --- |
| No optimisations | No | No | 15.95 | 148.13 | 130.65 | 130.65 | 1.13x |
| Preload only | Yes | No | 5.78 | 127.95 | 123.21 | 123.21 | 1.04x |
| KV cache only | No | Yes | 5.80 | 134.17 | 60.53 | 60.53 | 2.22x |
| Preload + KV cache | Yes | Yes | 5.04 | 124.47 | 60.90 | 60.90 | 2.04x |

## Graphs

![End-to-end decomposition latency by generation](planner_end_to_end_by_generation.svg)

![Request-only decomposition latency by generation](planner_request_only_by_generation.svg)

![First request vs steady-state latency](planner_first_vs_steady_state.svg)

## Mean End-to-End Latency by Generation

| Generation | No optimisations | Preload only | KV cache only | Preload + KV cache |
| --- | --- | --- | --- | --- |
| 1 | 148.13 | 127.95 | 134.17 | 124.47 |
| 2 | 132.30 | 124.13 | 59.17 | 58.45 |
| 3 | 129.00 | 122.30 | 61.89 | 63.36 |

## Mean Request-Only Latency by Generation

| Generation | No optimisations | Preload only | KV cache only | Preload + KV cache |
| --- | --- | --- | --- | --- |
| 1 | 132.18 | 127.95 | 128.37 | 124.47 |
| 2 | 132.30 | 124.13 | 59.17 | 58.45 |
| 3 | 129.00 | 122.30 | 61.89 | 63.36 |

## Artefacts

- Raw records: `raw_records.csv` (24 rows)
- Per-generation summary: `summary_by_generation.csv`
- Overview summary: `summary_overview.csv`
- Machine-readable bundle: `summary.json`

## Source Runs

- `L:\Coding\University\Dissertation\motion-backend\analysis\local_planner_benchmark\run_20260509_192429_utc`
- `L:\Coding\University\Dissertation\motion-backend\analysis\local_planner_benchmark\run_20260509_193847_utc`
- `L:\Coding\University\Dissertation\motion-backend\analysis\local_planner_benchmark\run_20260509_195804_utc`
- `L:\Coding\University\Dissertation\motion-backend\analysis\local_planner_benchmark\run_20260509_200701_utc`
