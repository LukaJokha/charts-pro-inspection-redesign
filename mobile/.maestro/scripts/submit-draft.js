// Approves and submits Alice's open draft, as the review screen does (INT-01-MOB tests that screen itself).
// It has no Uncertain findings: those would have to be decided one by one.
const login = http.post(`${API_URL}/api/v1/auth/login`, {
  headers: { "Content-Type": "application/json" },
  body: JSON.stringify({ email: "alice@demo.test", password: PASSWORD }),
});
const headers = { "Content-Type": "application/json", Authorization: `Bearer ${json(login.body).accessToken}` };
const base = `${API_URL}/api/v1/projects/${output.projectId}/visits`;
const until = new Date().getTime() + 60000;
let done = false;
while (!done && new Date().getTime() < until) {
  const draft = json(http.get(`${base}/drafts`, { headers: headers }).body)[0];
  if (!draft || draft.photosInProgress > 0) continue;
  for (const group of ["Issue", "Deadline"]) http.post(`${base}/${draft.visitId}/approve-all`, { headers: headers, body: JSON.stringify({ group: group }) });
  done = http.post(`${base}/${draft.visitId}/submit`, { headers: headers, body: "{}" }).ok;
}
if (!done) throw new Error("The first report could not be submitted");
