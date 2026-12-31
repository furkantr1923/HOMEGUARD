#!/usr/bin/env bash
# Sanal ev ağı (yalnızca Linux, root): her simülatör ayrı bir ağ ad alanında kendi IP ve MAC adresiyle çalışır.
# HomeGuard'ın keşif modülü böylece gerçek ARP/ICMP/mDNS/SSDP/TCP trafiğiyle sınanır. Gerçek donanım değildir.
# Kullanım: sanal-ag.sh baslat <Simulators klasörü> | durdur
set -e
NET=192.168.50; BR=hgbr0
stop() { for n in $(ip netns list | awk '/^hg-/{print $1}'); do for p in $(ip netns pids "$n"); do kill "$p" 2>/dev/null || true; done; ip netns del "$n" 2>/dev/null || true; done; for v in $(ip -o link show master $BR 2>/dev/null | awk -F'[ @:]+' '{print $2}'); do ip link del "$v" 2>/dev/null || true; done; ip link del $BR 2>/dev/null || true; }
if [ "$1" = durdur ]; then stop; exit 0; fi
SIM=$2/HomeGuard.Simulators; stop
ip link add $BR type bridge; ip addr add $NET.5/24 dev $BR; ip link set $BR up; ip route replace 224.0.0.0/4 dev $BR
node() { # rol son-oktet MAC [ek]
  ns=hg-$1; ip netns add "$ns"; ip link add "v$2" type veth peer name eth0 netns "$ns"; ip link set "v$2" master $BR up
  ip -n "$ns" link set eth0 address "$3"; ip -n "$ns" addr add $NET.$2/24 dev eth0; ip -n "$ns" link set eth0 up; ip -n "$ns" link set lo up; ip -n "$ns" route add default via $NET.5
  ip netns exec "$ns" setsid "$SIM" "$1" $NET.$2 $4 >/tmp/hg-$1.log 2>&1 < /dev/null &
}
node router 1 50:c7:bf:10:20:30; node tv 21 a8:23:fe:00:11:22; node yazici 30 3c:2a:f4:00:22:33; node hue 40 00:17:88:0a:1b:2c; node shelly 41 a8:03:2a:b1:23:45; node esphome 42 24:0a:c4:00:33:44
node homeassistant 50 b8:27:eb:00:44:55; node kamera 60 44:19:b6:00:55:66 "$RTSP_STREAM"; node nas 70 00:11:32:00:66:77; node sessiz 90 da:a1:19:00:77:88
sleep 4; cat /tmp/hg-*.log
