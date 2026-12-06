const { performance } = require('node:perf_hooks');

const baseUrl = (process.env.API_BASE_URL || 'http://localhost:3301').replace(/\/$/, '');
const concurrency = Number.parseInt(process.argv[2] || process.env.LOAD_CONCURRENCY || '20', 10);
const durationSeconds = Number.parseInt(process.argv[3] || process.env.LOAD_DURATION_SECONDS || '15', 10);

if (!Number.isInteger(concurrency) || concurrency < 1 || concurrency > 200) {
  throw new Error('Concurrency deve estar entre 1 e 200.');
}

if (!Number.isInteger(durationSeconds) || durationSeconds < 1 || durationSeconds > 300) {
  throw new Error('Duration deve estar entre 1 e 300 segundos.');
}

const routes = [
  { name: 'reunioes', path: '/api/reunioes?pageSize=20', latencies: [], errors: 0, requests: 0 },
  { name: 'piaps', path: '/api/piaps?pageSize=20', latencies: [], errors: 0, requests: 0 },
  { name: 'escalonamentos', path: '/api/escalonamentos?pageSize=20', latencies: [], errors: 0, requests: 0 },
  { name: 'dashboard', path: '/api/dashboard/1?pageSize=10&dias=10', latencies: [], errors: 0, requests: 0 },
];

const deadline = performance.now() + durationSeconds * 1000;
const startedAt = performance.now();
let nextRoute = 0;
const failures = [];

async function worker() {
  while (performance.now() < deadline) {
    const route = routes[nextRoute++ % routes.length];
    const requestStartedAt = performance.now();
    route.requests++;

    try {
      const response = await fetch(`${baseUrl}${route.path}`, {
        signal: AbortSignal.timeout(10000),
      });
      await response.arrayBuffer();
      route.latencies.push(performance.now() - requestStartedAt);
      if (!response.ok) {
        route.errors++;
        if (failures.length < 10) failures.push(`${route.name}: HTTP ${response.status}`);
      }
    } catch (error) {
      route.latencies.push(performance.now() - requestStartedAt);
      route.errors++;
      if (failures.length < 10) failures.push(`${route.name}: ${error.message}`);
    }
  }
}

function percentile(samples, percentileValue) {
  if (samples.length === 0) return null;
  const sorted = [...samples].sort((left, right) => left - right);
  const index = Math.min(sorted.length - 1, Math.ceil(percentileValue * sorted.length) - 1);
  return Number(sorted[index].toFixed(2));
}

(async () => {
  console.log(`Load test read-only: ${concurrency} workers, ${durationSeconds}s, ${baseUrl}`);
  await Promise.all(Array.from({ length: concurrency }, () => worker()));

  const elapsedSeconds = (performance.now() - startedAt) / 1000;
  const results = routes.map((route) => ({
    route: route.name,
    requests: route.requests,
    errors: route.errors,
    medianMs: percentile(route.latencies, 0.5),
    p95Ms: percentile(route.latencies, 0.95),
    p99Ms: percentile(route.latencies, 0.99),
  }));
  const totalRequests = routes.reduce((total, route) => total + route.requests, 0);
  const totalErrors = routes.reduce((total, route) => total + route.errors, 0);

  console.table(results);
  console.log(`Elapsed: ${elapsedSeconds.toFixed(2)}s; throughput: ${(totalRequests / elapsedSeconds).toFixed(2)} req/s; errors: ${totalErrors}`);
  if (failures.length > 0) console.error(failures.join('\n'));

  if (totalErrors > 0) process.exitCode = 1;
})();