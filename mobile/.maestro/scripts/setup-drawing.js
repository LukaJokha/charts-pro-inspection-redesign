// Creates a project as Nino, uploads the test building's drawing, publishes it (and a schedule) and assigns Alice.
// The published plan then has Floor 1 (1A, 1B) and Floor 2 (2A, 2B), and flat 2B has a Bedroom and a Bathroom.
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
const project = call("POST", "/projects", nino, { name: `${PREFIX} ${new Date().getTime().toString(36)}`, timeZone: "Asia/Tbilisi" });

const upload = http.post(`${API_URL}/api/v1/projects/${project.id}/drawings`, {
  headers: { Authorization: `Bearer ${nino}` },
  multipartForm: { file: { filePath: "../../../fixtures/test-building.dwg", mediaType: "application/octet-stream" } },
});
if (!upload.ok) throw new Error(`upload: ${upload.status} ${upload.body}`);
let drawing = json(upload.body);
const until = new Date().getTime() + 60000;
while (new Date().getTime() < until && (drawing.status === "Waiting" || drawing.status === "Reading")) drawing = call("GET", `/projects/${project.id}/drawings/${drawing.id}`, nino);
if (drawing.status !== "ReadyForReview") throw new Error(`drawing: ${drawing.status} ${drawing.statusReason}`);
const review = call("GET", `/projects/${project.id}/drawings/${drawing.id}/review`, nino);
call("POST", `/projects/${project.id}/drawings/${drawing.id}/publish`, nino, { version: review.version });

// Photos need a published schedule. This one is not due before 2030, so it changes nothing in these flows.
// SKIP_SCHEDULE=1 leaves it out (the app then says "Schedule not ready yet").
if (typeof SKIP_SCHEDULE === "undefined" || SKIP_SCHEDULE !== "1") {
  call("POST", `/projects/${project.id}/schedule/packages`, nino, { name: "Painting", trade: "painting", start: "2030", finish: "2030", wholeBuilding: true });
  call("POST", `/projects/${project.id}/schedule/publish`, nino, {});
}

// The AC units must be there by now: the demo AI sees one of the two in the Bedroom.
call("PUT", `/projects/${project.id}/checks`, nino, { keys: ["|AcUnit"] });

const alice = call("GET", "/users", nino).filter((u) => u.email === "alice@demo.test")[0];
call("POST", `/projects/${project.id}/members`, nino, { userId: alice.id, role: "Employee" });
output.projectId = project.id;
output.projectName = project.name;
