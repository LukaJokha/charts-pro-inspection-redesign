# Public server

Ubuntu droplet with Docker. Code lives in `/opt/chartspro`, secrets in `/opt/chartspro/deploy/.env` (mode 600, never committed):
`SITE_HOST`, `DB_PASSWORD`, `SEED_PASSWORD`, `ANTHROPIC_API_KEY`.

- Update: copy the committed code to the server (`git archive HEAD | ssh … tar x -C /opt/chartspro`), then in `deploy/`:
  `docker compose -f docker-compose.prod.yml up -d --build`.
- Set or change the Claude key: `deploy/set-ai-key.sh` on the server.
- Rule cards (what the AI may report): `deploy/cards/*.md`, and `deploy/cards/projects/<project id>.md` for facts about one site. Confidential: copy them with
  `scp`, never commit them. Restart the `api` container after a change. Without them the AI works by its general instructions.
- "Should be here" marks on the photos where planned items are missing: on. They cost one more AI call per such photo (at most 8 photos per visit), and
  only in projects with a published drawing. To switch them off, put `AI_PLACEMENT=false` in `deploy/.env` and run
  `docker compose -f docker-compose.prod.yml up -d api`.
- Backups: `deploy/backup.sh` runs nightly from cron into `/var/backups/chartspro` (14 days).
  Restore: `docker exec -i chartspro-db-1 pg_restore -U inspection -d inspection --clean < file.dump`.
- `SEED_PASSWORD` is only used when the accounts are first created.
