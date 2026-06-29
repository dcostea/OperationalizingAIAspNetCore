import http from 'k6/http';
import { check, sleep } from 'k6';

export const options = {
  scenarios: {
    spike_and_hold: {
      executor: 'ramping-vus',
      startVUs: 0,
      stages: [
        { duration: '5s', target: 5 },
        { duration: '10s', target: 20 },
        { duration: '15s', target: 35 },
        { duration: '10s', target: 10 },
        { duration: '5s', target: 0 }
      ]
    }
  },
  thresholds: {
    http_req_failed: ['rate<0.95'],
    http_req_duration: ['p(95)<2500']
  }
};

const baseUrl = __ENV.BASE_URL || 'http://localhost:5038';

export default function () {
  const payload = JSON.stringify({
    prompt: `Explain throughput limits. VU=${__VU} ITER=${__ITER}`
  });

  const params = {
    headers: {
      'Content-Type': 'application/json'
    }
  };

  const res = http.post(`${baseUrl}/ask`, payload, params);

  check(res, {
    'status is 200 or 429': (r) => r.status === 200 || r.status === 429,
    'body exists': (r) => r.body && r.body.length > 0
  });

  sleep(0.2);
}
