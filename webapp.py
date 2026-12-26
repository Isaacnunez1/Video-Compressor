"""The browser app: a small web server that only this computer can reach."""
import json
import shutil
import tempfile
import threading
import uuid
import webbrowser
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import parse_qs, quote, urlsplit

from compress import Cancelled, CompressError, Options, compress

PAGE = Path(__file__).with_name("index.html")
CHUNK = 1024 * 1024


class Job:
    def __init__(self, folder: Path, name: str, options: Options):
        self.folder = folder
        self.name = name
        self.options = options
        self.source = folder / "input"
        self.output = folder / "output.mp4"
        self.state = "queued"    # queued, working, done, failed
        self.progress = 0.0
        self.error = None
        self.before = self.after = 0
        self.process = None
        self.cancelled = False
        self.lock = threading.Lock()

    def _started(self, process):
        with self.lock:
            self.process = process
            if self.cancelled:
                raise Cancelled("Cancelled.")

    def cancel(self):
        with self.lock:
            self.cancelled = True
            if self.process and self.process.poll() is None:
                self.process.kill()

    def run(self, turn):
        try:
            with turn:    # ffmpeg uses every core, so do one video at a time
                if self.cancelled:
                    return
                self.state = "working"
                compress(self.source, self.output, self.options,
                         lambda f: setattr(self, "progress", f), self._started)
                self.after = self.output.stat().st_size
                self.state = "done"
        except CompressError as error:
            self.error, self.state = str(error), "failed"
        except Exception as error:
            self.error, self.state = f"Something went wrong: {error}", "failed"
        finally:
            self.source.unlink(missing_ok=True)
            if self.cancelled:
                shutil.rmtree(self.folder, ignore_errors=True)

    def status(self):
        return {"state": self.state, "progress": self.progress, "error": self.error,
                "before": self.before, "after": self.after}


class Server(ThreadingHTTPServer):
    daemon_threads = True

    def __init__(self, port, root: Path):
        super().__init__(("127.0.0.1", port), Handler)
        self.root = root
        self.jobs = {}
        self.turn = threading.Lock()

    def stop_jobs(self):
        for job in list(self.jobs.values()):
            job.cancel()


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def reply(self, status, body=b"", kind="application/json"):
        if not isinstance(body, bytes):
            body = json.dumps(body).encode()
        self.send_response(status)
        self.send_header("Content-Type", kind)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(body)

    def allowed(self, changes=False):
        """Keep other websites open in the browser from using this server."""
        port = self.server.server_address[1]
        ok = self.headers.get("Host") in (f"127.0.0.1:{port}", f"localhost:{port}")
        if changes:   # other sites can't send a custom header without permission
            ok = ok and self.headers.get("X-Compressor") == "1"
        if not ok:
            self.reply(403, {"error": "Not allowed."})
        return ok

    def find_job(self, path):
        parts = path.strip("/").split("/")
        job = self.server.jobs.get(parts[2]) if len(parts) > 2 and parts[:2] == ["api", "jobs"] else None
        if not job:
            self.reply(404, {"error": "Not found."})
        return job

    def do_GET(self):
        if not self.allowed():
            return
        path = urlsplit(self.path).path
        if path == "/":
            return self.reply(200, PAGE.read_bytes(), "text/html; charset=utf-8")
        job = self.find_job(path)
        if not job:
            return
        if not path.endswith("/file"):
            return self.reply(200, job.status())
        if job.state != "done":
            return self.reply(409, {"error": "Not ready yet."})
        name = quote(f"{Path(job.name).stem or 'video'}-compressed.mp4", safe="")
        with job.output.open("rb") as file:
            self.send_response(200)
            self.send_header("Content-Type", "video/mp4")
            self.send_header("Content-Length", str(job.after))
            self.send_header("Content-Disposition", f"attachment; filename*=UTF-8''{name}")
            self.end_headers()
            try:
                shutil.copyfileobj(file, self.wfile, CHUNK)
            except ConnectionError:
                pass    # download cancelled

    def do_POST(self):
        """Body: the video itself. Query: its name and the options."""
        if not self.allowed(changes=True):
            return
        url = urlsplit(self.path)
        if url.path != "/api/jobs":
            return self.reply(404, {"error": "Not found."})
        query = {k: v[0] for k, v in parse_qs(url.query).items()}
        try:
            options = Options(
                query.get("quality", "balanced"), query.get("codec", "h264"),
                float(query["size"]) if "size" in query else None,
                int(query["max_height"]) if "max_height" in query else None)
            remaining = int(self.headers.get("Content-Length", 0))
        except CompressError as error:
            return self.reply(400, {"error": str(error)})
        except ValueError:
            return self.reply(400, {"error": "Those settings aren't valid."})

        job_id = uuid.uuid4().hex
        folder = self.server.root / job_id
        folder.mkdir()
        job = Job(folder, query.get("name", "video"), options)
        job.before = remaining
        try:
            with job.source.open("wb") as file:
                while remaining > 0:
                    chunk = self.rfile.read(min(CHUNK, remaining))
                    if not chunk:
                        raise ConnectionError("upload stopped")
                    file.write(chunk)
                    remaining -= len(chunk)
        except ConnectionError:
            shutil.rmtree(folder, ignore_errors=True)
            return
        except OSError as error:
            shutil.rmtree(folder, ignore_errors=True)
            return self.reply(507, {"error": f"Could not store the video: {error.strerror}"})
        self.server.jobs[job_id] = job
        threading.Thread(target=job.run, args=(self.server.turn,), daemon=True).start()
        self.reply(201, {"id": job_id})

    def do_DELETE(self):
        if not self.allowed(changes=True):
            return
        path = urlsplit(self.path).path
        job = self.find_job(path)
        if job:
            self.server.jobs.pop(path.strip("/").split("/")[2], None)
            job.cancel()
            if job.state in ("done", "failed"):
                shutil.rmtree(job.folder, ignore_errors=True)
            self.reply(200, {})


def serve(port, open_browser=True):
    with tempfile.TemporaryDirectory(prefix="video-compressor-", ignore_cleanup_errors=True) as root:
        try:
            server = Server(port, Path(root))
        except OSError as error:
            raise CompressError(f"Could not use port {port} ({error.strerror}). Is the app "
                                "already running? Otherwise try --port 8770.")
        url = f"http://127.0.0.1:{server.server_address[1]}"
        print(f"Video compressor is running at {url}\nPress Ctrl+C to stop it.", flush=True)
        if open_browser:
            webbrowser.open(url)
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            print("\nStopped.")
        finally:
            server.stop_jobs()
            server.server_close()
