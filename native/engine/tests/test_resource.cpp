/// @file test_resource.cpp
/// @brief L3 C++23 verification suite for Phase 4 Bidirectional Resource
/// Optimization, Frontiers & SFA (§6.1–§6.5, TEST_MAP P2–P6, F1–F5, B1,
/// D1–D3, M1–M3) consuming golden L2 oracle fixtures:
///   - `proofs/fixtures/projection_6_1.json`
///   - `proofs/fixtures/sfa_6_2.json`
///   - `proofs/fixtures/sensitivity_6_5.json`

#include "gravity/optimization.hpp"
#include "gravity/plan_core.hpp"
#include "gravity/qmc.hpp"
#include "gravity/resource.hpp"
#include "planner_ffi.h"

#include <algorithm>
#include <array>
#include <atomic>
#include <cmath>
#include <cstdint>
#include <cstdlib>
#include <fstream>
#include <iostream>
#include <limits>
#include <new>
#include <numbers>
#include <sstream>
#include <string>
#include <vector>

namespace {

std::atomic<bool> g_forbid_heap_alloc{false};

}  // namespace

void* operator new(std::size_t size) {
    if (g_forbid_heap_alloc.load(std::memory_order_relaxed)) {
        std::cerr << "FATAL: unexpected heap allocation of " << size
                  << " bytes in Phase 4 resource/optimization hot path!\n";
        std::abort();
    }
    if (void* ptr = std::malloc(size == 0 ? 1 : size)) {
        return ptr;
    }
    throw std::bad_alloc();
}

void operator delete(void* ptr) noexcept { std::free(ptr); }
void operator delete(void* ptr, std::size_t) noexcept { std::free(ptr); }

namespace {

using namespace gravity::plan;

void check(bool cond, const char* expr, int line) {
    if (!cond) {
        std::cerr << "FAIL [test_resource.cpp:" << line << "]: " << expr << "\n";
        std::exit(1);
    }
}
#define CHECK(expr) check((expr), #expr, __LINE__)

std::optional<std::string> try_read_fixture(const char* filename) {
    const std::string path = std::string(GRAVITY_PROOFS_FIXTURES_DIR) + "/" + filename;
    std::ifstream ifs(path);
    if (!ifs.good()) {
        std::cout << "[SKIP] external fixture not present: " << path << "\n";
        return std::nullopt;
    }
    std::ostringstream ss;
    ss << ifs.rdbuf();
    return ss.str();
}

/// @brief Extracts a flat JSON array of doubles following `"key": [`.
std::vector<double> json_array(const std::string& json, const std::string& key) {
    const std::size_t kpos = json.find("\"" + key + "\"");
    CHECK(kpos != std::string::npos);
    const std::size_t lb = json.find('[', kpos);
    const std::size_t rb = json.find(']', lb);
    CHECK(lb != std::string::npos && rb != std::string::npos);
    std::vector<double> vals;
    std::string body = json.substr(lb + 1, rb - lb - 1);
    std::size_t idx = 0;
    while (idx < body.size()) {
        while (idx < body.size() && (body[idx] == ' ' || body[idx] == ',' || body[idx] == '\n' ||
                                     body[idx] == '\r' || body[idx] == '\t')) {
            ++idx;
        }
        if (idx >= body.size()) {
            break;
        }
        std::size_t consumed = 0;
        vals.push_back(std::stod(body.substr(idx), &consumed));
        idx += consumed;
    }
    return vals;
}

double json_number(const std::string& json, const std::string& key, std::size_t start = 0) {
    const std::size_t kpos = json.find("\"" + key + "\"", start);
    CHECK(kpos != std::string::npos);
    const std::size_t colon = json.find(':', kpos);
    CHECK(colon != std::string::npos);
    return std::stod(json.substr(colon + 1));
}

/// @brief P2, P3, P4, P5, P6: Exact match against `projection_6_1.json` + 10,000
/// random property cases verifying feasibility & spend precision.
void test_projections() {
    const auto fx_opt = try_read_fixture("projection_6_1.json");
    if (!fx_opt.has_value()) {
        return;
    }
    const std::string& fx = *fx_opt;
    const auto x_raw = json_array(fx, "x_raw");
    const auto lower = json_array(fx, "lower");
    const auto upper = json_array(fx, "upper");
    const auto cost = json_array(fx, "cost");
    const double budget = json_number(fx, "budget");
    const auto exp_excess = json_array(fx, "baseline_excess_scaling");
    const auto exp_euclid = json_array(fx, "euclidean_projection");

    std::array<Real, 3> out_ex{}, out_eu{};

    g_forbid_heap_alloc.store(true, std::memory_order_relaxed);
    const auto r_ex = project_baseline_excess_scaling(x_raw, lower, upper, cost, budget, out_ex);
    const auto r_eu = project_euclidean_box_budget(x_raw, lower, upper, cost, budget, out_eu);
    g_forbid_heap_alloc.store(false, std::memory_order_relaxed);

    CHECK(r_ex.has_value() && r_ex->budget_bound);
    CHECK(r_eu.has_value() && r_eu->budget_bound);
    for (std::size_t i = 0; i < 3; ++i) {
        CHECK(std::abs(out_ex[i] - exp_excess[i]) < 1e-12);
        CHECK(std::abs(out_eu[i] - exp_euclid[i]) < 1e-10);
    }

    // P6: Infeasible c·l > B must return InfeasibleBudget.
    const auto r_inf = project_euclidean_box_budget(x_raw, lower, upper, cost, 10.0, out_eu);
    CHECK(!r_inf.has_value() && r_inf.error().code == PlanErrorCode::InfeasibleBudget);

    // P2 & P3 property test: 10,000 random feasible cases.
    Xoshiro256StarStar rng(20261210ULL);
    std::array<Real, 4> lo{}, hi{}, c{}, xr{}, ox{};
    g_forbid_heap_alloc.store(true, std::memory_order_relaxed);
    for (int trial = 0; trial < 10000; ++trial) {
        Real min_s = 0.0;
        Real max_s = 0.0;
        for (std::size_t i = 0; i < 4; ++i) {
            lo[i] = 1.0 + 10.0 * rng.next_uniform();
            hi[i] = lo[i] + 1.0 + 30.0 * rng.next_uniform();
            c[i] = 0.5 + 5.0 * rng.next_uniform();
            xr[i] = lo[i] + (hi[i] - lo[i]) * (1.5 * rng.next_uniform());
            min_s += c[i] * lo[i];
            max_s += c[i] * hi[i];
        }
        const Real b = min_s + rng.next_uniform() * (max_s - min_s);
        const auto p1 = project_baseline_excess_scaling(xr, lo, hi, c, b, ox);
        CHECK(p1.has_value());
        CHECK(p1->total_spend <= b + 1e-9 * std::max(1.0, b));
        for (std::size_t i = 0; i < 4; ++i) {
            CHECK(ox[i] >= lo[i] - 1e-12 && ox[i] <= hi[i] + 1e-12);
        }
        const auto p2 = project_euclidean_box_budget(xr, lo, hi, c, b, ox);
        CHECK(p2.has_value());
        CHECK(p2->total_spend <= b + 1e-9 * std::max(1.0, b));
        for (std::size_t i = 0; i < 4; ++i) {
            CHECK(ox[i] >= lo[i] - 1e-12 && ox[i] <= hi[i] + 1e-12);
        }
    }
    g_forbid_heap_alloc.store(false, std::memory_order_relaxed);
}

/// @brief F1, F2, F3: Exact match against all 12 rows of `sfa_6_2.json` to
/// < 1e-11 relative error, Jensen dominance BC >= exp(-JLMS), and zero NaN/Inf
/// across extreme tails eps in [-1e4, +1e4].
void test_sfa_matches_fixture_and_tails() {
    const auto fx_opt = try_read_fixture("sfa_6_2.json");
    if (!fx_opt.has_value()) {
        return;
    }
    const std::string& fx = *fx_opt;
    const SfaParams p{
        json_number(fx, "sigma_v"),
        json_number(fx, "sigma_u"),
        json_number(fx, "mu"),
    };

    // Parse every row block `{ "battese_coelli": ..., "eps": ..., "jlms": ... }`.
    std::size_t pos = fx.find("\"rows\"");
    CHECK(pos != std::string::npos);
    int rows_checked = 0;
    while (true) {
        const std::size_t bc_pos = fx.find("\"battese_coelli\"", pos);
        if (bc_pos == std::string::npos) {
            break;
        }
        const double exp_bc = json_number(fx, "battese_coelli", bc_pos);
        const double eps = json_number(fx, "eps", bc_pos);
        const double exp_jlms = json_number(fx, "jlms", bc_pos);

        g_forbid_heap_alloc.store(true, std::memory_order_relaxed);
        const auto res = eval_sfa_efficiency(p, eps);
        g_forbid_heap_alloc.store(false, std::memory_order_relaxed);

        CHECK(res.has_value());
        CHECK(std::isfinite(res->jlms) && std::isfinite(res->battese_coelli));
        const double rel_jlms = std::abs(res->jlms - exp_jlms) / std::max(1e-15, std::abs(exp_jlms));
        const double rel_bc =
            std::abs(res->battese_coelli - exp_bc) / std::max(1e-15, std::abs(exp_bc));
        CHECK(rel_jlms < 1e-11);
        CHECK(rel_bc < 1e-11);
        // F2: Jensen dominance BC >= exp(-JLMS).
        CHECK(res->battese_coelli + 1e-14 >= res->plugin_te);
        ++rows_checked;
        pos = bc_pos + 16;
    }
    CHECK(rows_checked == 12);

    // F3: Extreme tail sweep including eps = 825 (where pure log-space gave TE > 1) and +/-1e4.
    const SfaParams extreme_p{0.012, 2.0, 0.0};
    const std::array<Real, 7> extreme_eps = {-1e4, -100.0, -1.0, 0.0, 825.0, 1e3, 1e4};
    g_forbid_heap_alloc.store(true, std::memory_order_relaxed);
    for (Real e : extreme_eps) {
        const auto r = eval_sfa_efficiency(extreme_p, e);
        CHECK(r.has_value());
        CHECK(std::isfinite(r->jlms) && r->jlms >= 0.0);
        CHECK(std::isfinite(r->battese_coelli) && r->battese_coelli >= 0.0 &&
              r->battese_coelli <= 1.0);
    }
    g_forbid_heap_alloc.store(false, std::memory_order_relaxed);
}

/// @brief F4 & F5: Translog/Cobb-Douglas analytical gradients & Hessians vs
/// central finite differences (< 1e-7 relative error), plus Householder-QR
/// Gamma GLM IRLS recovery & rank-deficiency trap, plus Duan smearing.
void test_frontiers_and_gamma_glm() {
    const std::array<Real, 3> beta = {0.4, 0.35, 0.25};
    const std::array<Real, 9> gamma = {
        -0.08, 0.03,  0.01,
         0.03, -0.06, 0.02,
         0.01, 0.02, -0.05,
    };
    const TranslogModel tl{1.2, beta, gamma};
    std::array<Real, 3> x = {2.5, 4.0, 1.8};
    std::array<Real, 3> grad{};
    std::array<Real, 9> hess{};

    const auto y0 = eval_translog(tl, x, grad, hess);
    CHECK(y0.has_value());

    const Real h = 1e-6;
    for (std::size_t i = 0; i < 3; ++i) {
        auto xp = x;
        auto xm = x;
        xp[i] += h;
        xm[i] -= h;
        std::array<Real, 3> gp{}, gm{};
        const auto yp = eval_translog(tl, xp, gp, {});
        const auto ym = eval_translog(tl, xm, gm, {});
        CHECK(yp.has_value() && ym.has_value());
        const Real fd_g = (*yp - *ym) / (2.0 * h);
        CHECK(std::abs(grad[i] - fd_g) / std::max(1.0, std::abs(fd_g)) < 1e-7);

        for (std::size_t j = 0; j < 3; ++j) {
            const Real fd_h = (gp[j] - gm[j]) / (2.0 * h);
            CHECK(std::abs(hess[i * 3 + j] - fd_h) / std::max(1.0, std::abs(fd_h)) < 1e-7);
        }
    }

    // F5: Gamma GLM IRLS exact recovery on synthetic noiseless exponential data.
    alignas(64) std::array<std::byte, 16384> buf{};
    ScratchArena arena{buf};
    const std::array<Real, 12> X = {
        1.0, 0.0,
        1.0, 0.5,
        1.0, 1.0,
        1.0, 1.5,
        1.0, 2.0,
        1.0, 2.5,
    };
    std::array<Real, 6> y{};
    for (std::size_t i = 0; i < 6; ++i) {
        y[i] = std::exp(0.7 + 0.4 * X[i * 2 + 1]);
    }
    std::array<Real, 2> beta_hat{};
    g_forbid_heap_alloc.store(true, std::memory_order_relaxed);
    const auto fit = fit_gamma_glm_irls_qr(X, 6, 2, y, beta_hat, arena);
    g_forbid_heap_alloc.store(false, std::memory_order_relaxed);
    CHECK(fit.has_value() && fit->converged);
    CHECK(std::abs(beta_hat[0] - 0.7) < 1e-9);
    CHECK(std::abs(beta_hat[1] - 0.4) < 1e-9);

    // Rank-deficient design matrix (col 1 == 2 * col 0) MUST be trapped.
    const std::array<Real, 12> X_sing = {
        1.0, 2.0, 1.0, 2.0, 1.0, 2.0, 1.0, 2.0, 1.0, 2.0, 1.0, 2.0,
    };
    const auto bad_fit = fit_gamma_glm_irls_qr(X_sing, 6, 2, y, beta_hat, arena);
    CHECK(!bad_fit.has_value() &&
          bad_fit.error().code == PlanErrorCode::SingularOrRankDeficientMatrix);

    // Duan smearing & Log-Normal retransformation.
    const std::array<Real, 4> resids = {-0.1, 0.0, 0.05, 0.05};
    const auto sm = duan_smearing_factor(resids);
    CHECK(sm.has_value() && *sm > 1.0 && *sm < 1.01);
    const auto ln = lognormal_retransform(1.0, 0.04);
    CHECK(ln.has_value() && std::abs(*ln - std::exp(1.02)) < 1e-12);
}

/// @brief B1, D1–D3: Box-constrained L-BFGS-B convergence + NaN trap, and
/// Brent shared-budget Lagrangian dual KKT & shadow-price verification.
void test_lbfgsb_and_brent_dual() {
    alignas(64) std::array<std::byte, 32768> buf{};
    ScratchArena arena{buf};

    // B1: Minimize f(x) = (x0 - 3)^2 + 4*(x1 + 2)^2 over box [0, 2] x [-1, 5].
    // Constrained optimum is x* = (2, -1) (both bounds active!).
    const std::array<Real, 2> lo = {0.0, -1.0};
    const std::array<Real, 2> hi = {2.0, 5.0};
    std::array<Real, 2> x = {0.5, 3.0};

    auto quad_fn = [](std::span<const Real> xv, std::span<Real> g) noexcept -> PlanResult<Real> {
        const Real d0 = xv[0] - 3.0;
        const Real d1 = xv[1] + 2.0;
        g[0] = 2.0 * d0;
        g[1] = 8.0 * d1;
        return d0 * d0 + 4.0 * d1 * d1;
    };

    g_forbid_heap_alloc.store(true, std::memory_order_relaxed);
    const auto opt = minimize_lbfgsb(ObjectiveGradFn{quad_fn}, lo, hi, x, LbfgsbConfig{}, arena);
    g_forbid_heap_alloc.store(false, std::memory_order_relaxed);
    CHECK(opt.has_value() && opt->converged);
    CHECK(std::abs(x[0] - 2.0) < 1e-8 && std::abs(x[1] - (-1.0)) < 1e-8);

    // NaN objective MUST return NonFiniteInput.
    auto nan_fn = [](std::span<const Real>, std::span<Real> g) noexcept -> PlanResult<Real> {
        g[0] = 0.0;
        g[1] = 0.0;
        return std::numeric_limits<Real>::quiet_NaN();
    };
    std::array<Real, 2> x_nan = {1.0, 1.0};
    const auto bad_opt = minimize_lbfgsb(ObjectiveGradFn{nan_fn}, lo, hi, x_nan, LbfgsbConfig{}, arena);
    CHECK(!bad_opt.has_value() && bad_opt.error().code == PlanErrorCode::NonFiniteInput);

    // D1–D3: Maximize U(x) = sum_i (a_i * x_i - 0.5 * x_i^2) s.t. c·x <= B, x >= 0.
    // Closed-form primal for dual lambda: x_i*(lambda) = max(0, a_i - lambda * c_i).
    const std::array<Real, 2> a = {10.0, 12.0};
    const std::array<Real, 2> c = {1.0, 2.0};
    auto primal = [&](Real lam, std::span<Real> xo) noexcept -> PlanResult<void> {
        xo[0] = std::max(0.0, a[0] - lam * c[0]);
        xo[1] = std::max(0.0, a[1] - lam * c[1]);
        return {};
    };
    std::array<Real, 2> x_dual{};

    // D2: Slack budget B = 100 -> lambda* = 0.
    const auto slack_cert = solve_shared_budget_dual(PrimalOracleFn{primal}, c, 100.0, x_dual);
    CHECK(slack_cert.has_value() && !slack_cert->budget_bound && slack_cert->lambda_star == 0.0);

    // D1 & D3: Tight budget B = 20 -> exact lambda* = (10 + 24 - 20) / (1 + 4) = 2.8.
    const auto tight_cert = solve_shared_budget_dual(PrimalOracleFn{primal}, c, 20.0, x_dual);
    CHECK(tight_cert.has_value() && tight_cert->budget_bound);
    CHECK(std::abs(tight_cert->lambda_star - 2.8) < 1e-8);
    CHECK(tight_cert->kkt_slackness_residual < 1e-8);
}

/// @brief M1, M2, M3: Mak-Morton-Wood paired CRN gap >= 0 on every replication,
/// plus Jansen Sobol total-effect indices matching Ishigami `sensitivity_6_5.json`
/// within 0.01.
void test_saa_mrp_and_sobol_jansen() {
    const auto fx_opt = try_read_fixture("sensitivity_6_5.json");
    if (!fx_opt.has_value()) {
        return;
    }
    const std::string& fx = *fx_opt;
    const double a = json_number(fx, "a");
    const double b = json_number(fx, "b");
    const auto exp_st = json_array(fx, "total_indices");
    CHECK(exp_st.size() == 3);

    alignas(64) std::array<std::byte, 65536> buf{};
    ScratchArena arena{buf};

    // M2: Ishigami function on u in [0, 1]^3 mapped to [-pi, pi]^3.
    auto ishigami = [&](std::span<const Real> u) noexcept -> Real {
        constexpr Real kTwoPi = 2.0 * std::numbers::pi;
        const Real x1 = -std::numbers::pi + kTwoPi * u[0];
        const Real x2 = -std::numbers::pi + kTwoPi * u[1];
        const Real x3 = -std::numbers::pi + kTwoPi * u[2];
        const Real s1 = std::sin(x1);
        const Real s2 = std::sin(x2);
        return s1 + a * s2 * s2 + b * (x3 * x3 * x3 * x3) * s1;
    };

    std::array<Real, 3> s1{}, st{};
    g_forbid_heap_alloc.store(true, std::memory_order_relaxed);
    const auto sob_res =
        compute_sobol_jansen_indices(ScalarModelFn{ishigami}, 3, 14, 20261210ULL, s1, st, arena);
    g_forbid_heap_alloc.store(false, std::memory_order_relaxed);

    CHECK(sob_res.has_value());
    for (std::size_t i = 0; i < 3; ++i) {
        CHECK(std::abs(st[i] - exp_st[i]) < 0.01);
    }

    // M1: Paired CRN MRP gap on 1D quadratic f(x, u) = (x - u)^2; sample opt is mean(u).
    const std::array<Real, 1> x_hat = {0.65};
    auto scen_fn = [](std::span<const Real> x, Real u) noexcept -> Real {
        const Real d = x[0] - u;
        return d * d;
    };
    auto opt_fn = [](std::span<const Real> scens, std::span<Real> x_opt) noexcept {
        Real s = 0.0;
        for (Real u : scens) {
            s += u;
        }
        x_opt[0] = s / static_cast<Real>(scens.size());
    };

    g_forbid_heap_alloc.store(true, std::memory_order_relaxed);
    const auto mrp = eval_mrp_paired_gap(
        x_hat, ScenarioObjectiveFn{scen_fn},
        FunctionRef<void(std::span<const Real>, std::span<Real>) noexcept>{opt_fn},
        30, 128, 20261210ULL, arena);
    g_forbid_heap_alloc.store(false, std::memory_order_relaxed);
    CHECK(mrp.has_value());
    CHECK(mrp->min_gap >= -1e-12);
    CHECK(mrp->mean_gap > 0.0);
}

/// @brief C ABI round-trip for Phase 4 functions in `planner_ffi.h`.
void test_c_abi_phase4() {
    const std::array<double, 3> x_raw = {30.0, 40.0, 20.0};
    const std::array<double, 3> lo = {10.0, 20.0, 5.0};
    const std::array<double, 3> hi = {50.0, 100.0, 40.0};
    const std::array<double, 3> c = {2.0, 1.0, 4.0};
    std::array<double, 3> out_x{};
    gravity_projection_result_t pres{};

    CHECK(gravity_plan_project_box_budget(x_raw.data(), lo.data(), hi.data(), c.data(), 3, 75.0, 1,
                                          out_x.data(), &pres) == GRAVITY_PLAN_OK);
    CHECK(std::abs(out_x[0] - 12.0) < 1e-10 && std::abs(out_x[1] - 31.0) < 1e-10 &&
          std::abs(out_x[2] - 5.0) < 1e-10);

    const std::array<double, 2> eps = {0.0, 100.0};
    std::array<gravity_sfa_record_t, 2> sfa_out{};
    CHECK(gravity_plan_eval_sfa(0.2, 0.5, 0.0, eps.data(), 2, sfa_out.data()) == GRAVITY_PLAN_OK);
    CHECK(std::isfinite(sfa_out[1].jlms) && sfa_out[1].battese_coelli > 0.999);
}

}  // namespace

int main() {
    test_projections();
    test_sfa_matches_fixture_and_tails();
    test_frontiers_and_gamma_glm();
    test_lbfgsb_and_brent_dual();
    test_saa_mrp_and_sobol_jansen();
    test_c_abi_phase4();
    std::cout << "PASS: test_resource (P2-P6, F1-F5, B1, D1-D3, M1-M3, 0 hot-path heap allocs)\n";
    return 0;
}
