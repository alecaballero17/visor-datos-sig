#!/usr/bin/env bash
# Despliegue SOLO WEB (Blazor) en Ubuntu 24.04. Uso: bash deploy-web-ec2.sh <URL_REPO_GIT>
set -euo pipefail
REPO="${1:?Pasa la URL del repositorio}"

# Swap de 2GB (el build de .NET necesita memoria en instancias de 1GB)
if ! swapon --show | grep -q swapfile; then
  sudo fallocate -l 2G /swapfile && sudo chmod 600 /swapfile
  sudo mkswap /swapfile && sudo swapon /swapfile
  echo '/swapfile none swap sw 0 0' | sudo tee -a /etc/fstab
fi

# Docker
if ! command -v docker >/dev/null; then
  curl -fsSL https://get.docker.com | sudo sh
  sudo usermod -aG docker "$USER"
fi

[ -d app ] || git clone "$REPO" app
cd app && git pull
sudo docker compose -f docker-compose.web.yml up -d --build
sudo docker compose -f docker-compose.web.yml ps
