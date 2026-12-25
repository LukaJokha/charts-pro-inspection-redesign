// MOB-01: the server has exactly three photos in the Flat 2B visit.
const login = http.post(`${API_URL}/api/v1/auth/login`, {
  headers: { "Content-Type": "application/json" },
  body: JSON.stringify({ email: "alice@demo.test", password: PASSWORD }),
});
const token = json(login.body).accessToken;
const drafts = json(http.get(`${API_URL}/api/v1/projects/${output.projectId}/visits/drafts`, { headers: { Authorization: `Bearer ${token}` } }).body);
const visit = drafts.filter((d) => d.floorName === "Floor 2" && d.flatName === "2B")[0];
if (!visit) throw new Error("No Flat 2B visit on the server");
if (visit.photoCount !== 3) throw new Error(`Expected 3 photos in the Flat 2B visit, found ${visit.photoCount}`);
