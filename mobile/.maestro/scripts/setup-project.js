// Creates a fresh project through the public API as Nino and assigns Alice,
// so each run starts from an empty Flat 2B. Maestro's JS: http.*, json(), output.
function login(email) {
  const r = http.post(`${API_URL}/api/v1/auth/login`, {
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ email: email, password: PASSWORD }),
  });
  if (!r.ok) throw new Error(`login ${email}: ${r.status} ${r.body}`);
  return json(r.body).accessToken;
}
function post(token, path, body) {
  const r = http.post(`${API_URL}/api/v1${path}`, {
    headers: { "Content-Type": "application/json", Authorization: `Bearer ${token}` },
    body: JSON.stringify(body),
  });
  if (!r.ok) throw new Error(`${path}: ${r.status} ${r.body}`);
  return json(r.body);
}
const nino = login("nino@demo.test");
const name = `${PREFIX} ${new Date().getTime().toString(36)}`;
const project = post(nino, "/projects", { name: name, timeZone: "Asia/Tbilisi" });
const floors = { "Floor 1": ["1A", "1B"], "Floor 2": ["2A", "2B"] };
for (const floorName in floors) {
  const floor = post(nino, `/projects/${project.id}/floors`, { name: floorName });
  for (const flat of floors[floorName]) post(nino, `/projects/${project.id}/floors/${floor.id}/flats`, { name: flat });
}
const users = json(http.get(`${API_URL}/api/v1/users`, { headers: { Authorization: `Bearer ${nino}` } }).body);
const alice = users.filter((u) => u.email === "alice@demo.test")[0];
post(nino, `/projects/${project.id}/members`, { userId: alice.id, role: "Employee" });
output.projectId = project.id;
output.projectName = name;
