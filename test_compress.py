"""Run with: python3 -m unittest   (needs ffmpeg)"""
import http.client
import json
import subprocess
import tempfile
import threading
import time
import unittest
from pathlib import Path

from compress import CompressError, Options, compress, default_output, main, probe
from webapp import Server


def make_video(path, size="640x360", seconds=4, audio=True, extra=()):
    command = ["ffmpeg", "-y", "-loglevel", "error", "-f", "lavfi", "-i",
               f"testsrc2=size={size}:rate=30:duration={seconds},noise=alls=12:allf=t"]
    if audio:
        command += ["-f", "lavfi", "-i", f"sine=duration={seconds}", "-c:a", "aac"]
    subprocess.run([*command, "-c:v", "libx264", "-preset", "ultrafast", "-crf", "12",
                    "-pix_fmt", "yuv420p", *extra, str(path)], check=True)
    return path


class TempCase(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.dir = Path(temp.name)


class CompressTests(TempCase):
    def test_quality_levels(self):
        source = make_video(self.dir / "a b'%d.mp4")
        sizes = [compress(source, self.dir / f"{q}.mp4", Options(q)).stat().st_size
                 for q in ("high", "balanced", "small")]
        self.assertGreater(source.stat().st_size, sizes[0])
        self.assertEqual(sizes, sorted(sizes, reverse=True))
        info = probe(self.dir / "small.mp4")
        self.assertEqual((info.width, info.height, info.audio_channels), (640, 360, 1))
        self.assertAlmostEqual(info.duration, 4, delta=0.2)

    def test_target_size(self):
        source = make_video(self.dir / "in.mp4", "1280x720", 6)
        for codec in ("h264", "h265"):
            for megabytes in (0.3, 1):
                with self.subTest(codec=codec, megabytes=megabytes):
                    seen = []
                    out = compress(source, self.dir / f"{codec}{megabytes}.mp4",
                                   Options(codec=codec, size_mb=megabytes), seen.append)
                    self.assertLessEqual(out.stat().st_size, megabytes * 1e6)
                    self.assertGreater(out.stat().st_size, megabytes * 0.6e6)
                    self.assertEqual(seen[-1], 1.0)

    def test_resolution_portrait_and_odd(self):
        tall = make_video(self.dir / "tall.mp4", "360x640")
        info = probe(compress(tall, self.dir / "t.mp4", Options(max_height=180)))
        self.assertEqual((info.width, info.height), (180, 320))
        info = probe(compress(tall, self.dir / "t2.mp4", Options(max_height=1080)))
        self.assertEqual((info.width, info.height), (360, 640))
        odd = make_video(self.dir / "odd.mkv", "321x241", extra=["-pix_fmt", "yuv444p"])
        info = probe(compress(odd, self.dir / "o.mp4", Options()))
        self.assertEqual((info.width % 2, info.height % 2), (0, 0))

    def test_no_audio(self):
        source = make_video(self.dir / "in.mp4", audio=False)
        self.assertEqual(probe(compress(source, self.dir / "o.mp4", Options())).audio_channels, 0)

    def test_refusals_leave_nothing_behind(self):
        source = make_video(self.dir / "in.mp4")
        small = compress(source, self.dir / "small.mp4", Options("small"))
        junk = self.dir / "junk.mp4"
        junk.write_text("not a video")
        before = sorted(self.dir.iterdir())
        original = source.read_bytes()
        for path, out, options in [
            (junk, "x.mp4", Options()),
            (source, "in.mp4", Options()),
            (source, "x.mp4", Options(size_mb=0.01)),
            (source, "x.mp4", Options(size_mb=500)),
            (small, "x.mp4", Options("high")),
        ]:
            with self.subTest(path=path.name, options=options), self.assertRaises(CompressError):
                compress(path, self.dir / out, options)
        with self.assertRaisesRegex(CompressError, "could not be read"):
            compress(junk, self.dir / "x.mp4", Options(size_mb=2))
        self.assertEqual(sorted(self.dir.iterdir()), before)
        self.assertEqual(source.read_bytes(), original)

    def test_command_line(self):
        source = make_video(self.dir / "in.mp4")
        self.assertEqual(main([str(source), "-q", "small"]), 0)
        self.assertEqual(default_output(source).name, "in-compressed-2.mp4")
        self.assertEqual(main([str(self.dir / "missing.mp4")]), 1)


class WebTests(TempCase):
    def setUp(self):
        super().setUp()
        self.server = Server(0, self.dir)
        threading.Thread(target=self.server.serve_forever, daemon=True).start()
        self.addCleanup(self.server.server_close)
        self.addCleanup(self.server.shutdown)

    def request(self, method, path, body=None, headers=None):
        connection = http.client.HTTPConnection("127.0.0.1", self.server.server_address[1])
        connection.request(method, path, body, {"X-Compressor": "1"} if headers is None else headers)
        response = connection.getresponse()
        data = response.read()
        connection.close()
        return response, data

    def wait(self, check):
        deadline = time.time() + 60
        while not check():
            self.assertLess(time.time(), deadline, "timed out")
            time.sleep(0.05)

    def test_round_trip(self):
        body = make_video(self.dir / "in.mp4").read_bytes()
        response, data = self.request("POST", "/api/jobs?name=caf%C3%A9.mov&quality=small", body)
        self.assertEqual(response.status, 201)
        url = "/api/jobs/" + json.loads(data)["id"]
        self.wait(lambda: json.loads(self.request("GET", url)[1])["state"] in ("done", "failed"))
        status = json.loads(self.request("GET", url)[1])
        self.assertEqual(status["state"], "done", status)
        response, data = self.request("GET", url + "/file")
        self.assertEqual(len(data), status["after"])
        self.assertIn("caf%C3%A9-compressed.mp4", response.headers["Content-Disposition"])
        self.request("DELETE", url)
        self.assertEqual([p.name for p in self.dir.iterdir()], ["in.mp4"])

    def test_cancel(self):
        source = make_video(self.dir / "in.mp4", "1920x1080", 10)
        _, data = self.request("POST", "/api/jobs?codec=h265", source.read_bytes())
        job_id = json.loads(data)["id"]
        job = self.server.jobs[job_id]
        self.wait(lambda: job.process)
        self.request("DELETE", "/api/jobs/" + job_id)
        self.wait(lambda: not job.folder.exists())
        self.assertIsNotNone(job.process.poll())

    def test_rejects_other_sites_and_bad_input(self):
        self.assertEqual(self.request("GET", "/", headers={"Host": "evil.example"})[0].status, 403)
        self.assertEqual(self.request("POST", "/api/jobs", b"x", headers={})[0].status, 403)
        self.assertEqual(self.request("POST", "/api/jobs?size=nan", b"x")[0].status, 400)
        self.assertEqual(self.request("GET", "/api/jobs/nope")[0].status, 404)


if __name__ == "__main__":
    unittest.main()
