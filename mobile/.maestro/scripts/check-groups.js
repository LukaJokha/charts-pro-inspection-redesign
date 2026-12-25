// GROUPS-01 seen by the supervisor: the list has the counts Alice saw, and the rejected finding is still in its group.
const login = http.post(`${API_URL}/api/v1/auth/login`, {
  headers: { "Content-Type": "application/json" },
  body: JSON.stringify({ email: "nino@demo.test", password: PASSWORD }),
});
const headers = { Authorization: `Bearer ${json(login.body).accessToken}` };
const base = `${API_URL}/api/v1/projects/${output.projectId}/reports`;
const row = json(http.get(base, { headers: headers }).body).reports[0];
const report = json(http.get(`${base}/${row.visitId}`, { headers: headers }).body);
const found = report.findings.map((f) => `${f.group}|${f.kind}|${f.decision}`).join(",");
if (JSON.stringify(row.groups) !== '{"issues":2,"deadlines":1,"uncertain":2}' || found !== "Issue|Ai|Approved,Issue|Missing|Approved,Deadline|Overdue|Approved,Uncertain|Overdue|Approved,Uncertain|Ai|Rejected")
  throw new Error(`Unexpected report: ${JSON.stringify(row.groups)} ${found}`);
