use std::fs;
use std::path::PathBuf;
use std::process::Command;

fn exe_path() -> &'static str {
    env!("CARGO_BIN_EXE_rnest-sparrow")
}

fn temp_dir(name: &str) -> PathBuf {
    let dir = std::env::temp_dir().join(format!("rnest_proto_{}_{}", name, std::process::id()));
    let _ = fs::remove_dir_all(&dir);
    fs::create_dir_all(&dir).unwrap();
    dir
}

fn run_job(work_dir: &PathBuf, job_json: &str, extra_args: &[&str]) -> serde_json::Value {
    let job_path = work_dir.join("job.json");
    fs::write(&job_path, job_json).unwrap();
    let mut cmd = Command::new(exe_path());
    cmd.current_dir(work_dir)
        .arg("-i")
        .arg(&job_path)
        .args(extra_args);
    let out = cmd.output().expect("spawn rnest-sparrow");
    assert!(
        out.status.success(),
        "rnest-sparrow failed: {}\n{}",
        String::from_utf8_lossy(&out.stdout),
        String::from_utf8_lossy(&out.stderr)
    );
    let final_path = work_dir.join("output").join("final_job.json");
    let text = fs::read_to_string(&final_path).expect("output/final_job.json missing");
    serde_json::from_str(&text).expect("valid JSON")
}

#[test]
fn roundtrip_single_part_and_exact_strip_height_90_deg() {
    let dir = temp_dir("exact_h");
    // 100x40 rectangle rotated by 90 deg becomes 40x100, fitting strip_height = 100 exactly.
    let job = serde_json::json!({
        "name": "job",
        "strip_height": 100.0,
        "items": [{
            "id": 0,
            "demand": 2,
            "allowed_orientations": [90.0],
            "shape": { "type": "simple_polygon", "data": [[10.0, 20.0], [110.0, 20.0], [110.0, 60.0], [10.0, 60.0]] }
        }]
    });
    let sol = run_job(&dir, &job.to_string(), &["--max-iterations=300", "--workers=1", "-s", "1", "--unknown-flag"]);
    let items = sol["solution"]["layout"]["placed_items"].as_array().unwrap();
    assert_eq!(items.len(), 2);
    for p in items {
        assert!((p["transformation"]["rotation"].as_f64().unwrap() - 90.0).abs() < 1e-6);
    }
    let width = sol["solution"]["strip_width"].as_f64().unwrap();
    assert!((width - 80.0).abs() < 1e-3, "expected width 80, got {width}");
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn cw_and_ccw_contours_and_inches_work_together() {
    let dir = temp_dir("cw_ccw_in");
    // Strip height 30.5 (inch scale), mixed CW and CCW squares of 10x10.
    let job = serde_json::json!({
        "name": "job",
        "strip_height": 30.5,
        "items": [
            {
                "id": 0,
                "demand": 3,
                "allowed_orientations": [0.0, 90.0],
                "shape": { "type": "simple_polygon", "data": [[0.0, 0.0], [10.0, 0.0], [10.0, 10.0], [0.0, 10.0]] }
            },
            {
                "id": 1,
                "demand": 3,
                "allowed_orientations": [0.0, 180.0],
                "shape": { "type": "simple_polygon", "data": [[0.0, 0.0], [0.0, 10.0], [10.0, 10.0], [10.0, 0.0]] }
            },
            {
                "id": 2,
                "demand": 0,
                "shape": { "type": "simple_polygon", "data": [[0.0, 0.0], [5.0, 0.0], [5.0, 5.0]] }
            }
        ]
    });
    let sol = run_job(&dir, &job.to_string(), &["--max-iterations", "300", "-s", "1", "--workers", "1"]);
    let items = sol["solution"]["layout"]["placed_items"].as_array().unwrap();
    assert_eq!(items.len(), 6);
    let width = sol["solution"]["strip_width"].as_f64().unwrap();
    assert!(width <= 20.01, "6 10x10 squares on 30.5 strip fit in 20, got {width}");
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn same_seed_is_bitwise_deterministic_across_runs() {
    let dir1 = temp_dir("det1");
    let dir2 = temp_dir("det2");
    let job = serde_json::json!({
        "name": "job",
        "strip_height": 200.0,
        "items": [
            { "id": 0, "demand": 4, "allowed_orientations": [0.0, 90.0, 180.0, 270.0],
              "shape": { "type": "simple_polygon", "data": [[0.0, 0.0], [90.0, 0.0], [70.0, 40.0], [0.0, 40.0]] } },
            { "id": 1, "demand": 4, "allowed_orientations": [0.0, 90.0, 180.0, 270.0],
              "shape": { "type": "simple_polygon", "data": [[0.0, 0.0], [60.0, 0.0], [60.0, 30.0], [20.0, 30.0], [20.0, 60.0], [0.0, 60.0]] } }
        ]
    });
    let s1 = run_job(&dir1, &job.to_string(), &["--max-iterations", "300", "-s", "2", "--workers", "2"]);
    let s2 = run_job(&dir2, &job.to_string(), &["--max-iterations", "300", "-s", "2", "--workers", "2"]);
    assert_eq!(
        s1["solution"]["layout"]["placed_items"],
        s2["solution"]["layout"]["placed_items"]
    );
    let _ = fs::remove_dir_all(&dir1);
    let _ = fs::remove_dir_all(&dir2);
}
