// Daybreak's offline harness. New-WinRustBenchmark.ps1 prepends the pinned,
// unmodified WinRust in-memory index, query logic and upstream MIT licence.
// No volume scan, pipe, shell API or external dependency is linked.
use std::hint::black_box;
use std::time::Instant;

const FILES: usize = 100_000;
const TEAMS: usize = 37;
const FIRST: usize = 3 + TEAMS;
const WARM_UP: usize = 5;
const SAMPLES: usize = 21;
const NAMES: [&str; 8] = [
    "Budget report", "Annual summary", "ReleaseChecklist", "ProjectPlan",
    "Quarterly accounts", "Budget draft", "Weekly report", "Annual Progress Report",
];
const EXTENSIONS: [&str; 5] = ["pdf", "xlsx", "md", "txt", "docx"];

fn filename(i: usize) -> String {
    format!("{} {i}.{}", NAMES[i % NAMES.len()], EXTENSIONS[i % EXTENSIONS.len()])
}

fn path(i: usize) -> String {
    format!(r"C:\Example\Documents\Team {}\{}", i % TEAMS, filename(i))
}

fn expected(q: &str, i: usize) -> bool {
    match q {
        "budget" => matches!(i % 8, 0 | 5),
        "report annual" => i % 8 == 7,
        "checklist" => i % 8 == 2,
        "98765" => i == 98_765,
        "quartz" | "budegt" | "bdgt" | "apr" => false,
        "*.pdf" => i % 5 == 0,
        _ => unreachable!(),
    }
}

fn main() {
    // Each name is prepared before starting the timer. The synthetic directory
    // slots supply parents for full_path. None match any of the queries.
    let names: Vec<_> = (0..FILES).map(filename).collect();
    let started = Instant::now();
    let mut index = Index::new();
    index.insert(1, 0, "Example");
    index.insert(2, 1, "Documents");
    for t in 0..TEAMS {
        index.insert((3 + t) as u64, 2, &format!("Team {t}"));
    }
    for (i, name) in names.iter().enumerate() {
        index.insert((FIRST + i) as u64, (3 + i % TEAMS) as u64, name);
    }
    index.shrink();
    let build = started.elapsed();
    assert_eq!(index.len(), FILES + 2 + TEAMS);
    drop(names);
    let workers = std::thread::available_parallelism().map_or(1, |n| n.get()).min(8);
    println!("WinRust v0.9.0 | files={FILES} | parent_slots={} | max_threads={workers} | index_insert_and_shrink_ms={:.3}",
        FIRST - 1, build.as_secs_f64() * 1000.);
    println!("query,hits,id_sum,returned,median_ms,p95_ms");
    for q in ["budget", "report annual", "checklist", "98765", "quartz", "*.pdf", "budegt", "bdgt", "apr"] {
        let terms = split_terms(q);
        let ids: Vec<_> = (0..FILES).filter(|&i| expected(q, i)).collect();
        // Untimed full-set parity check with production matching. Empty rules
        // and no repeated or implied terms, exactly as in query_page below.
        let observed = index.par_filter_map(|rec, name| {
            terms.iter().all(|t| term_matches(name, t)).then(|| rec as usize - FIRST)
        });
        assert!(observed == ids, "Unexpected complete ID set for {q}");
        let mut elapsed = [0_f64; SAMPLES];
        for n in 0..WARM_UP + SAMPLES {
            let start = Instant::now();
            let (paths, hits) = query(&index, 'C', &split_terms(black_box(q)), &[]);
            let duration = start.elapsed();
            if n >= WARM_UP {
                elapsed[n - WARM_UP] = duration.as_secs_f64() * 1000.;
            }
            // Verify every return outside the timed section. Ranking and
            // tie-breaks can differ between the products.
            assert_eq!(hits, ids.len());
            assert_eq!(paths.len(), hits.min(SHOW));
            let mut unique = std::collections::HashSet::new();
            for item in paths {
                let i = item.rsplit_once(' ').unwrap().1.split_once('.').unwrap().0.parse::<usize>().unwrap();
                assert!(ids.binary_search(&i).is_ok());
                assert_eq!(item, path(i));
                assert!(unique.insert(i));
            }
        }
        elapsed.sort_by(f64::total_cmp);
        let sum: u64 = ids.iter().map(|&i| i as u64).sum();
        println!("{q},{},{sum},{},{:.3},{:.3}", ids.len(), ids.len().min(SHOW), elapsed[10], elapsed[19]);
    }
}
