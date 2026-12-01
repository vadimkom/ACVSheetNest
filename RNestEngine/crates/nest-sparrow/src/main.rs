//! `rnest-sparrow` — our engine behind the command line of `sparrow.exe`, so
//! ACVSheetNest (SheetNest) can run either engine on the same job.
//!
//! In: `-i job.json` (a jagua-rs strip-packing instance: `strip_height` and
//! `items` with `id`, `demand`, `shape.data`, optional `allowed_orientations`).
//! Out: `output/final_<name>.json` in the working directory, the shape of
//! sparrow's solution (`solution.layout.placed_items[].transformation`,
//! `solution.layout.density`). A `dens: NN.N%` line goes to stdout on each
//! improvement, where the caller reads its progress.

use nest_engine::{nest_strip, Config, StripItem};
use nest_geom::SvgPoint;
use std::io::Write;

#[derive(serde::Deserialize)]
struct Job {
    #[serde(default)]
    name: String,
    strip_height: f64,
    #[serde(default)]
    items: Vec<Item>,
}

#[derive(serde::Deserialize)]
struct Item {
    id: usize,
    demand: u32,
    shape: Shape,
    /// Degrees. Absent = any angle.
    #[serde(default)]
    allowed_orientations: Option<Vec<f64>>,
}

#[derive(serde::Deserialize)]
struct Shape {
    data: Vec<[f64; 2]>,
}

struct Args {
    input: String,
    max_iterations: Option<u64>,
    seed: u64,
    workers: Option<usize>,
}

fn parse_args() -> Args {
    let mut a = Args {
        input: String::new(),
        max_iterations: None,
        seed: 0,
        workers: None,
    };
    let mut it = std::env::args().skip(1);
    while let Some(raw) = it.next() {
        let (flag, inline_val) = match raw.split_once('=') {
            Some((k, v)) => (k, Some(v.to_string())),
            None => (raw.as_str(), None),
        };
        let mut take_val = || -> Option<String> {
            inline_val.clone().or_else(|| it.next())
        };
        match flag {
            "-i" | "--input" => {
                if let Some(v) = take_val() {
                    a.input = v;
                }
            }
            "--max-iterations" => {
                if let Some(v) = take_val() {
                    a.max_iterations = v.parse().ok();
                }
            }
            "-s" | "--rng-seed" => {
                if let Some(v) = take_val() {
                    if let Ok(s) = v.parse() {
                        a.seed = s;
                    }
                }
            }
            "--workers" => {
                if let Some(v) = take_val() {
                    if let Ok(w) = v.parse::<usize>() {
                        a.workers = Some(w.max(1));
                    }
                }
            }
            "-x" | "--early-termination" => {}
            "--shrink-step" | "--max-fails" | "--compress-share" | "--compress-step"
            | "--no-improve-limit" | "--strike-limit" | "-t" | "--global-time" | "-e"
            | "--exploration" | "-c" | "--compression" => {
                if inline_val.is_none() {
                    let _ = it.next();
                }
            }
            _ => {}
        }
    }
    if a.input.is_empty() {
        eprintln!("usage: rnest-sparrow -i <job.json> [--max-iterations N] [-s SEED] [-x] [--workers N]");
        std::process::exit(2);
    }
    a
}

fn env_u64(name: &str) -> Option<u64> {
    std::env::var(name).ok().and_then(|v| v.trim().parse().ok())
}

fn run() -> Result<(), String> {
    let args = parse_args();
    let started = std::time::Instant::now();
    let raw_text = std::fs::read_to_string(&args.input)
        .map_err(|e| format!("cannot read {}: {e}", args.input))?;
    let text = raw_text.trim_start_matches('\u{feff}');
    let job: Job = serde_json::from_str(text)
        .map_err(|e| format!("cannot parse {}: {e}", args.input))?;

    if !job.strip_height.is_finite() || job.strip_height <= 0.0 {
        return Err(format!("invalid strip_height: {}", job.strip_height));
    }

    let name = if job.name.is_empty() {
        "job".to_string()
    } else {
        job.name.clone()
    };

    let items: Vec<StripItem> = job
        .items
        .iter()
        .filter(|i| i.demand > 0 && i.shape.data.len() >= 3)
        .filter_map(|i| {
            let pts: Vec<SvgPoint> = i
                .shape
                .data
                .iter()
                .filter(|p| p[0].is_finite() && p[1].is_finite())
                .map(|p| SvgPoint::new(p[0], p[1]))
                .collect();
            (pts.len() >= 3).then(|| StripItem {
                id: i.id,
                demand: i.demand,
                outer: pts,
                allowed_orientations: i.allowed_orientations.clone(),
            })
        })
        .collect();

    let total_demand: u32 = items.iter().map(|i| i.demand).sum();
    if total_demand == 0 {
        let out = serde_json::json!({
            "name": name,
            "strip_height": job.strip_height,
            "solution": {
                "strip_width": 0.0,
                "layout": { "container_id": 0, "placed_items": [], "density": 0.0 },
                "density": 0.0,
                "run_time_sec": started.elapsed().as_secs_f64(),
            },
        });
        std::fs::create_dir_all("output").map_err(|e| format!("cannot create output: {e}"))?;
        let path = format!("output/final_{name}.json");
        write_whole(&path, &serde_json::to_string(&out).unwrap_or_default())?;
        return Ok(());
    }

    let config = Config {
        spacing: 0.0,
        seed: args.seed,
        max_iterations: args.max_iterations.unwrap_or(300),
        // Bounded by work, never by the clock: the same job and seed give the
        // same layout on any PC, busy or idle. RNEST_WORK=0 lifts the cap.
        work_limit: match env_u64("RNEST_WORK") {
            Some(0) => None,
            Some(v) => Some(v),
            None => Some(DEFAULT_WORK),
        },
        ..Config::default()
    };

    let solve = || {
        nest_strip(job.strip_height, &items, &config, |w, dens| {
            println!(
                "[{:.2}s] width: {w:.3}, dens: {:.1}%",
                started.elapsed().as_secs_f64(),
                dens * 100.0
            );
            let _ = std::io::stdout().flush();
        })
    };

    let result = match args.workers {
        Some(w) => {
            let pool = rayon::ThreadPoolBuilder::new()
                .num_threads(w)
                .build()
                .map_err(|e| format!("thread pool error: {e}"))?;
            pool.install(solve)
        }
        None => solve(),
    }
    .map_err(|e| format!("nest error: {e}"))?;

    let placed: Vec<serde_json::Value> = result
        .placements
        .iter()
        .map(|p| {
            serde_json::json!({
                "item_id": p.item_id,
                "transformation": {
                    "rotation": p.rotation,
                    "translation": p.translation,
                },
            })
        })
        .collect();

    let out = serde_json::json!({
        "name": name,
        "strip_height": job.strip_height,
        "solution": {
            "strip_width": result.strip_width,
            "layout": {
                "container_id": 0,
                "placed_items": placed,
                "density": result.density,
            },
            "density": result.density,
            "run_time_sec": started.elapsed().as_secs_f64(),
        },
    });

    println!(
        "[rnest] placed {} of {}, width: {:.3}, dens: {:.1}%",
        result.placements.len(),
        total_demand,
        result.strip_width,
        result.density * 100.0
    );
    std::fs::create_dir_all("output").map_err(|e| format!("cannot create output: {e}"))?;
    if std::env::var_os("RNEST_SVG").is_some() {
        let polys: Vec<Vec<SvgPoint>> = result
            .placements
            .iter()
            .map(|p| p.world_outer.clone())
            .collect();
        write_svg(
            &format!("output/final_{name}.svg"),
            &polys,
            result.strip_width,
            job.strip_height,
        );
    }
    let path = format!("output/final_{name}.json");
    write_whole(&path, &serde_json::to_string(&out).unwrap_or_default())?;
    Ok(())
}

/// Writes the answer to a side file and renames it into place, so a crash
/// mid-write never leaves a cut-off `final_*.json` for the host to read.
fn write_whole(path: &str, text: &str) -> Result<(), String> {
    let tmp = format!("{path}.part");
    std::fs::write(&tmp, text).map_err(|e| format!("cannot write {tmp}: {e}"))?;
    std::fs::rename(&tmp, path).map_err(|e| format!("cannot rename {tmp} to {path}: {e}"))
}

/// Default work cap of one strip search (see `Config::work_limit`).
const DEFAULT_WORK: u64 = 4_000_000_000;

fn main() {
    match std::panic::catch_unwind(std::panic::AssertUnwindSafe(run)) {
        Ok(Ok(())) => {}
        Ok(Err(e)) => {
            eprintln!("{e}");
            std::process::exit(1);
        }
        Err(_) => {
            eprintln!("rnest-sparrow internal error (panic caught)");
            std::process::exit(1);
        }
    }
}

/// Optional debug SVG (`RNEST_SVG=1`).
fn write_svg(path: &str, polys: &[Vec<SvgPoint>], width: f64, height: f64) {
    let mut s = format!(
        "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {width:.1} {height:.1}\"><rect width=\"{width:.1}\" height=\"{height:.1}\" fill=\"#fff\" stroke=\"#000\" stroke-width=\"2\"/>"
    );
    for p in polys {
        let pts: Vec<String> = p
            .iter()
            .map(|q| format!("{:.2},{:.2}", q.x, height - q.y))
            .collect();
        s.push_str(&format!(
            "<polygon points=\"{}\" fill=\"#9cf\" stroke=\"#024\" stroke-width=\"1\"/>",
            pts.join(" ")
        ));
    }
    s.push_str("</svg>");
    let _ = std::fs::write(path, s);
}
