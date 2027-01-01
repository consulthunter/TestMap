"""Passes connections on to one place. It runs in a container with a network, for an agent in a container without one.

    python3 relay.py <port> <target host> <target port>
"""
import asyncio
import sys


async def copy(reader, writer):
    try:
        while data := await reader.read(65536):
            writer.write(data)
            await writer.drain()
    except OSError:
        pass
    finally:
        try:
            writer.write_eof()
        except OSError:
            pass


async def pass_on(reader, writer, host, port):
    try:
        target_reader, target_writer = await asyncio.open_connection(host, port)
    except OSError as problem:
        print(f"{host}:{port}: {problem}", file=sys.stderr, flush=True)
        writer.close()
        return
    await asyncio.gather(copy(reader, target_writer), copy(target_reader, writer))
    target_writer.close()
    writer.close()


async def main(port, host, target):
    server = await asyncio.start_server(lambda r, w: pass_on(r, w, host, target), "0.0.0.0", port)
    async with server:
        await server.serve_forever()


if __name__ == "__main__":
    asyncio.run(main(int(sys.argv[1]), sys.argv[2], int(sys.argv[3])))
