// The server filed the two photos under the rooms that were tapped on the plan.
const login = http.post(`${API_URL}/api/v1/auth/login`, {
  headers: { "Content-Type": "application/json" },
  body: JSON.stringify({ email: "alice@demo.test", password: PASSWORD }),
});
const headers = { Authorization: `Bearer ${json(login.body).accessToken}` };
const drafts = json(http.get(`${API_URL}/api/v1/projects/${output.projectId}/visits/drafts`, { headers: headers }).body);
if (drafts.length !== 1 || drafts[0].flatName !== "2B") throw new Error(`drafts: ${JSON.stringify(drafts)}`);
const review = json(http.get(`${API_URL}/api/v1/projects/${output.projectId}/visits/${drafts[0].visitId}/review`, { headers: headers }).body);
const rooms = review.report.photos.map((p) => (p.room ? p.room.name : "-")).sort().join(",");
if (rooms !== "Bathroom,Bedroom") throw new Error(`rooms: ${rooms}`);
