// Publishes the fixture schedule of PROJECT_ID as Nino: Monolith (whole building, by 30 June 2026) and Blocks (Floor 2, by 31 March 2027).
function call(method, path, token, body) {
  const r = http.request(`${API_URL}/api/v1${path}`, {
    method: method,
    headers: { "Content-Type": "application/json", Authorization: `Bearer ${token}` },
    body: body ? JSON.stringify(body) : undefined,
  });
  if (!r.ok) throw new Error(`${method} ${path}: ${r.status} ${r.body}`);
  return json(r.body);
}
const login = http.post(`${API_URL}/api/v1/auth/login`, {
  headers: { "Content-Type": "application/json" },
  body: JSON.stringify({ email: "nino@demo.test", password: PASSWORD }),
});
if (!login.ok) throw new Error(`login: ${login.status} ${login.body}`);
const nino = json(login.body).accessToken;
const floor2 = call("GET", `/projects/${PROJECT_ID}/building`, nino).floors.filter((f) => f.name === "Floor 2")[0];
call("POST", `/projects/${PROJECT_ID}/schedule/packages`, nino, { name: "Monolith", trade: "structure", start: "2025", finish: "2026-06-30", wholeBuilding: true });
call("POST", `/projects/${PROJECT_ID}/schedule/packages`, nino, { name: "Blocks", trade: "masonry", start: "2026-07", finish: "2027-03-31", wholeBuilding: false, floorIds: [floor2.id] });
call("POST", `/projects/${PROJECT_ID}/schedule/publish`, nino, {});
