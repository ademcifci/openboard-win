import { createServer, connect } from "node:net";
const remote = process.argv[2];
if (!remote || !/^\d+\.\d+\.\d+\.\d+$/.test(remote)) throw new Error("Missing test VM address");
createServer((socket) => {
  const target = connect(18791, remote);
  socket.on("error", () => target.destroy()); target.on("error", () => socket.destroy());
  socket.pipe(target).pipe(socket);
}).listen(18792, "127.0.0.1");
