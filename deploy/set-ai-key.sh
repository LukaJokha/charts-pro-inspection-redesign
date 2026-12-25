#!/bin/sh
# Run on the server. Asks for the Claude API key (typing is hidden), stores it in .env and restarts the API.
cd "$(dirname "$0")" || exit 1
printf 'Paste the Claude API key and press Enter (nothing will be shown): '
stty -echo; read -r KEY; stty echo; echo
KEY=$(printf %s "$KEY" | tr -d ' \r\n')
case "$KEY" in sk-ant-*) ;; *) echo "That is not a Claude API key (it starts with sk-ant-). Nothing was changed."; exit 1;; esac
umask 077
grep -v '^ANTHROPIC_API_KEY=' .env > .env.new; printf 'ANTHROPIC_API_KEY=%s\n' "$KEY" >> .env.new; mv .env.new .env
docker compose -f docker-compose.prod.yml up -d api && echo "Saved. The AI is switched on."
