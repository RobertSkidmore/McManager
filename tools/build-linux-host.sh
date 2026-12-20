#!/bin/bash
# Builds the Linux download for "run servers on another computer" (no app needed there):
#   publish/linux/McManager-host-linux-{x64,arm64}.tar.gz  ->  tar xzf ...; cd mcmanager; ./install.sh
# McManager's "Install over SSH" downloads these from the newest GitHub release (tools/release-linux-host.sh).
set -euo pipefail
cd "$(dirname "$0")/.."
export PATH="$HOME/.dotnet:$PATH"
out=publish/linux
rm -rf "$out"; mkdir -p "$out"
for arch in ${ARCHES:-x64 arm64}; do
stage=$out/mcmanager; rm -rf "$stage"; mkdir -p "$stage"
for p in Host Agent; do
  dotnet publish McManager.$p -c Release -r linux-$arch --self-contained -p:PublishSingleFile=true -o "$out/tmp-$p" >/dev/null
done
cp "$out/tmp-Host/mcmanager-host" "$out/tmp-Agent/mcmanager-agent" "$stage/"
cat > "$stage/install.sh" <<'SH'
#!/bin/bash
# McManager for Linux: runs Minecraft servers here; you manage them from McManager on your own PC.
set -e
cd "$(dirname "$0")"
chmod +x mcmanager-host mcmanager-agent
./mcmanager-host install
echo
echo "McManager is running and starts with this computer."
echo "Now pair it: ./mcmanager-host pair   (shows a 6-digit code to type on your PC)"
SH
chmod +x "$stage/install.sh"
cat > "$stage/README.txt" <<'TXT'
McManager for Linux (no screen needed)

1. ./install.sh            starts McManager now and whenever this computer starts
2. ./mcmanager-host pair   shows a 6-digit code
3. On your own PC, in McManager: New server -> Where should it run? -> Another computer, type the code.

Your servers live in ~/.local/share/mcmanager. Remove McManager with ./mcmanager-host uninstall
(servers and worlds are kept). If a firewall is on, allow TCP 47801 and UDP 47802 from your home
network for pairing, the game ports (TCP 25565 and up) for players on your network, TCP 47803 for
resource packs, and UDP + TCP 19132 and up if you let Bedrock players join.
TXT
tar -C "$out" -czf "$out/McManager-host-linux-$arch.tar.gz" mcmanager
rm -rf "$out"/tmp-* "$stage"
done
ls -la "$out"
