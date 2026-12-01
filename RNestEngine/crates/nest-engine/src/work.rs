//! Deterministic work accounting for the strip search.
//!
//! SheetNest wants the same answer from the same job and seed on any machine,
//! busy or idle, so the search is bounded by work done, never by the clock.
//! The hot primitives add to a per-thread counter. A parallel attempt reports
//! the work it did on its own thread; the main flow charges that sum after the
//! batch, plus its own sequential work, and checks the budget only between
//! steps on the main thread. The sum does not depend on how rayon scheduled the
//! batch, so the point where the budget runs out is the same on every run.

use std::cell::Cell;

thread_local! {
    static DONE: Cell<u64> = const { Cell::new(0) };
}

/// Charges `n` units of work to the current thread.
#[inline]
pub(crate) fn add(n: usize) {
    DONE.with(|d| d.set(d.get().wrapping_add(n as u64)));
}

/// Work done on the current thread so far.
#[inline]
pub(crate) fn done() -> u64 {
    DONE.with(|d| d.get())
}

/// Runs `f` and returns its result with the work it did on this thread.
/// `f` must not start rayon work itself, or stolen tasks would be counted in.
#[inline]
pub(crate) fn measured<T>(f: impl FnOnce() -> T) -> (T, u64) {
    let start = done();
    let r = f();
    (r, done().wrapping_sub(start))
}

/// The work budget of one `nest_strip` call. Lives on the main flow's thread.
pub(crate) struct Budget {
    limit: Option<u64>,
    used: Cell<u64>,
    mark: Cell<u64>,
}

impl Budget {
    pub(crate) fn new(limit: Option<u64>) -> Self {
        Self { limit, used: Cell::new(0), mark: Cell::new(done()) }
    }

    /// Charges the sequential work this thread did since the last call.
    fn sync(&self) {
        let d = done();
        self.used.set(self.used.get().wrapping_add(d.wrapping_sub(self.mark.get())));
        self.mark.set(d);
    }

    /// Call before a parallel batch.
    pub(crate) fn before_parallel(&self) {
        self.sync();
    }

    /// Call after a parallel batch with the summed work of its tasks. Whatever
    /// this thread did meanwhile was part of those tasks and is not charged twice.
    pub(crate) fn after_parallel(&self, tasks_work: u64) {
        self.mark.set(done());
        self.used.set(self.used.get().wrapping_add(tasks_work));
    }

    /// True once the budget is spent. Only between steps, on the main flow.
    pub(crate) fn out(&self) -> bool {
        self.sync();
        self.limit.is_some_and(|l| self.used.get() >= l)
    }

    pub(crate) fn used(&self) -> u64 {
        self.sync();
        self.used.get()
    }
}
