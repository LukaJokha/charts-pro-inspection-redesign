#!/bin/sh
# Nightly database dump (photos are in the database). Keeps 14 days.
set -e
D=/var/backups/chartspro; mkdir -p $D; chmod 700 $D
F=$D/inspection-$(date +%Y%m%d-%H%M).dump
docker exec chartspro-db-1 pg_dump -U inspection -Fc inspection > $F.part && mv $F.part $F
find $D -name '*.dump' -mtime +14 -delete
