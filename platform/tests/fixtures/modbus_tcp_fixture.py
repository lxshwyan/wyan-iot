#!/usr/bin/env python3
"""Small Modbus TCP wire fixture used by the production-path acceptance test."""

from __future__ import annotations

import argparse
import socketserver
import struct
import threading


class State:
    def __init__(self) -> None:
        self.lock = threading.Lock()
        self.holding: dict[int, int] = {0: 37}
        self.coils: dict[int, bool] = {}


STATE = State()


class Handler(socketserver.BaseRequestHandler):
    def handle(self) -> None:
        while True:
            header = self._read_exactly(7)
            if header is None:
                return
            transaction, protocol, length, unit = struct.unpack(">HHHB", header)
            if protocol != 0 or length < 2:
                return
            pdu = self._read_exactly(length - 1)
            if pdu is None:
                return
            response = self._dispatch(pdu)
            self.request.sendall(
                struct.pack(">HHHB", transaction, 0, len(response) + 1, unit) + response
            )

    def _read_exactly(self, length: int) -> bytes | None:
        data = bytearray()
        while len(data) < length:
            chunk = self.request.recv(length - len(data))
            if not chunk:
                return None
            data.extend(chunk)
        return bytes(data)

    @staticmethod
    def _dispatch(pdu: bytes) -> bytes:
        function = pdu[0]
        address = struct.unpack(">H", pdu[1:3])[0]
        with STATE.lock:
            if function == 1:
                return bytes((1, 1, 1 if STATE.coils.get(address, False) else 0))
            if function == 3:
                quantity = struct.unpack(">H", pdu[3:5])[0]
                values = b"".join(
                    struct.pack(">H", STATE.holding.get(address + offset, 0))
                    for offset in range(quantity)
                )
                return bytes((3, len(values))) + values
            if function == 5:
                STATE.coils[address] = struct.unpack(">H", pdu[3:5])[0] == 0xFF00
                print(f"coil[{address}]={STATE.coils[address]}", flush=True)
                return pdu
            if function == 6:
                STATE.holding[address] = struct.unpack(">H", pdu[3:5])[0]
                return pdu
            if function == 16:
                quantity = struct.unpack(">H", pdu[3:5])[0]
                for offset in range(quantity):
                    start = 6 + offset * 2
                    STATE.holding[address + offset] = struct.unpack(">H", pdu[start : start + 2])[0]
                return bytes((16,)) + pdu[1:5]
        return bytes((function | 0x80, 1))


class Server(socketserver.ThreadingTCPServer):
    allow_reuse_address = True
    daemon_threads = True


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--host", default="0.0.0.0")
    parser.add_argument("--port", type=int, default=1502)
    args = parser.parse_args()
    with Server((args.host, args.port), Handler) as server:
        print(f"Modbus TCP fixture listening on {args.host}:{args.port}", flush=True)
        server.serve_forever()


if __name__ == "__main__":
    main()
