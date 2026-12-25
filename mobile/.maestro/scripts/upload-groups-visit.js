// Sends the three photos of GROUPS-01 as Alice's app does: two of flat 2B's Bedroom and one of its Bathroom, taken on 1 May 2027.
const login = http.post(`${API_URL}/api/v1/auth/login`, {
  headers: { "Content-Type": "application/json" },
  body: JSON.stringify({ email: "alice@demo.test", password: PASSWORD }),
});
const headers = { Authorization: `Bearer ${json(login.body).accessToken}` };
const base = `${API_URL}/api/v1/projects/${output.projectId}`;
const floor2 = json(http.get(`${base}/building`, { headers: headers }).body).floors.filter((f) => f.name === "Floor 2")[0];
const plan = json(http.get(`${base}/floors/${floor2.id}/plan`, { headers: headers }).body);
const photos = [
  ["groups-1-bedroom-a.jpg", "Bedroom", "b279612ea1e9ac6744c828d0c1fc609b89bf4e71e1bc1af6f78331f3a71a7842"],
  ["groups-1-bedroom-b.jpg", "Bedroom", "7b1343667396a6ac715edafa5927a8a54852807a72e82bb1aef98e85ef6e5bd1"],
  ["groups-1-bathroom.jpg", "Bathroom", "a0009623233ce08c32588c0c5661138945c1efc2413bc235aefb3c1f85d91b7b"],
];
photos.forEach((p, i) => {
  const r = http.post(`${base}/photos`, {
    headers: headers,
    multipartForm: {
      file: { filePath: `../../../fixtures/${p[0]}`, mediaType: "image/jpeg" },
      sha256: p[2],
      flatId: plan.flats.filter((f) => f.name === "2B")[0].id,
      roomId: plan.rooms.filter((x) => x.name === p[1])[0].id,
      goProFileName: `100GOPRO/GOPR000${i + 1}.JPG`,
    },
  });
  if (!r.ok) throw new Error(`${p[0]}: ${r.status} ${r.body}`);
});
