#!/bin/sh
# docker exec devemediamanager reset-password [username]
exec /app/docker/entrypoint.sh reset-password "$@"
