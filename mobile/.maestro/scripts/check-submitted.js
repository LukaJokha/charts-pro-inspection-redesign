// INT-01-MOB step 5 seen by the supervisor: the day 1 report is submitted with 37.5% and Alice as employee.
const login = http.post(`${API_URL}/api/v1/auth/login`, {
  headers: { "Content-Type": "application/json" },
  body: JSON.stringify({ email: "nino@demo.test", password: PASSWORD }),
});
const token = json(login.body).accessToken;
const list = json(http.get(`${API_URL}/api/v1/projects/${output.projectId}/reports`, { headers: { Authorization: `Bearer ${token}` } }).body);
if (list.reports.length !== 1) throw new Error(`Expected 1 submitted report, found ${list.reports.length}`);
const r = list.reports[0];
if (r.flatName !== "2B" || r.progress !== 37.5 || r.employee.name !== "Alice" || r.approvedFindings !== 2)
  throw new Error(`Unexpected report: ${JSON.stringify(r)}`);
