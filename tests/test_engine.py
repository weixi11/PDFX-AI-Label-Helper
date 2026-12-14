import base64
from hashlib import sha256
from http.server import HTTPServer
from io import BytesIO
import json
import os
from pathlib import Path
import socket
import subprocess
import tempfile
import threading
import unittest
import zipfile

from PIL import Image
from engine import updates
from loopback import Handler


class PipeTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.server = HTTPServer(("127.0.0.1",0), Handler)
        threading.Thread(target=cls.server.serve_forever,daemon=True).start()
        cls.addClassCleanup(cls.server.server_close)
        cls.addClassCleanup(cls.server.shutdown)

    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        (self.root/"rules").mkdir()
        (self.root/"rules/calculation.json").write_bytes(Path("rules/example.json").read_bytes())
        (self.root/"rules/test.md").write_text("synthetic")
        self.settings = dict(api_key="dummy-test-token", model="vision",rule_file="rules/test.md",
                             base_url=f"http://127.0.0.1:{self.server.server_port}/v1")
        data = BytesIO()
        Image.new("RGB",(128,128),"white").save(data,"PNG")
        self.image = base64.b64encode(data.getvalue()).decode()
        self.env = dict(os.environ,AIANNOTATION_DATA_DIR=tmp.name,NO_PROXY="127.0.0.1")
        for name in ("HTTP_PROXY","HTTPS_PROXY","ALL_PROXY"):
            self.env.pop(name,None)

    def call(self, action="analyze", **kw):
        request = dict(action=action,settings=self.settings,image=self.image,height="3")
        request.update(kw)
        out = subprocess.run(["dist/AIAnnotation/Engine/worker.exe"], input=json.dumps(request).encode(),
                             capture_output=True,check=True,env=self.env,timeout=15)
        self.assertNotIn(b"dummy-test-token",out.stdout+out.stderr)
        return json.loads(out.stdout.splitlines()[-1])

    def test_analysis(self):
        result = self.call()
        self.assertIn("groups",result)
        self.assertEqual(result["groups"][0]["above_results"],["VP(R)/DI/100/3.000/"])

    def test_manual_upvc_never_changes_recognition(self):
        self.server.prompts = []
        self.settings.update(model="capture-prompt", upvc_override_enabled=True)
        first = self.call()["groups"]
        self.settings["upvc_override_enabled"] = False
        second = self.call()["groups"]
        self.assertEqual(first, second)
        self.assertIn("/DI/", first[0]["above_result"])
        self.assertEqual(len(self.server.prompts), 2)
        self.assertEqual(*self.server.prompts)

    def test_reasoning_effort_sent_and_omitted(self):
        self.server.reasoning_requests = []
        self.settings["model"] = "capture-reasoning"
        for value in ("none", "low", "", "invalid"):
            self.settings["reasoning_effort"] = value
            self.assertIn("groups", self.call())
        self.assertEqual(
            self.server.reasoning_requests,
            [{"effort": "none"}, {"effort": "low"}, None, None],
        )

    def test_reasoning_effort_fallback(self):
        self.server.reasoning_requests = []
        self.settings.update(model="reject-none-reasoning", reasoning_effort="none")
        self.assertIn("groups", self.call())
        self.assertEqual(
            self.server.reasoning_requests,
            [{"effort": "none"}, {"effort": "low"}],
        )
        self.server.reasoning_requests = []
        self.settings.update(model="reject-all-reasoning", reasoning_effort="none")
        self.assertIn("groups", self.call())
        self.assertEqual(
            self.server.reasoning_requests,
            [{"effort": "none"}, {"effort": "low"}, None],
        )

    def test_unverified_code_kept_for_review(self):
        self.settings["model"] = "unverified"
        result = self.call()["groups"][0]
        self.assertTrue(result["review_required"])
        self.assertEqual("low", result["confidence"])

    def test_floor_scope(self):
        self.settings.update(elevation_table_enabled=True,elevation_table_text="Floor\tHeight\n3/F\t3.1\n2/F\t3.2")
        floors = self.call("floors")["floors"]
        self.assertEqual(len(floors),2)
        self.settings.update(scope_start_floor=floors[1],scope_end_floor=floors[0])
        self.assertEqual(self.call("scope")["summary"],"6.300")
        self.assertEqual(self.call("scope",total="8")["summary"],"8.000")
        self.assertIn("error",self.call("scope",total="-3"))

    def test_wps_table(self):
        self.settings.update(elevation_table_enabled=True, elevation_table_text=(
            'Floor\t"Level\n(mPD)"\t"Height\n(m)"\r\nTR/F\t25.50\t\r\n'
            '5/F\t22.50\t3.00\r\n3/F\t19.50\t3.00\r\nG/F\t2.50\t4.00\r\nB1/F\t-1.50\t4.00'))
        floors = self.call("floors")["floors"]
        self.assertEqual(floors, ["5F","3F","G","B1F"])
        self.settings.update(scope_start_floor="B1F",scope_end_floor="5F")
        self.assertEqual(self.call("scope")["summary"],"14.000")
        self.settings["elevation_table_text"]="TR/F\t25.5\t\n2/F\t22.5\t3.0"
        self.assertEqual(self.call("floors")["floors"],["2F"])

    def test_malformed_image_and_recovery(self):
        self.assertIn("error",self.call(image="invalid"))
        self.assertEqual(self.call("models")["models"],["vision"])

    def test_secret(self):
        self.settings["model"]="invalid"
        self.assertIn("error",self.call())
        for log in (self.root/"logs").glob("*"):
            self.assertNotIn(b"dummy-test-token",log.read_bytes())

    def test_socks_handshake(self):
        # A local SOCKS5 peer rejects auth. The greeting proves socksio was packaged.
        with socket.socket() as sock:
            sock.bind(("127.0.0.1",0))
            sock.listen()
            sock.settimeout(6)
            greeting=[]
            def peer():
                with sock.accept()[0] as conn:
                    greeting.append(conn.recv(64))
                    conn.sendall(b"\x05\xff")
            t=threading.Thread(target=peer,daemon=True)
            t.start()
            self.env.update(NO_PROXY="",HTTP_PROXY=f"socks5://127.0.0.1:{sock.getsockname()[1]}")
            self.assertIn("error",self.call("models"))
            t.join(7)
            self.assertEqual(greeting,[b"\x05\x01\x00"])

    def test_bad_hash_and_traversal(self):
        archive=self.root/"bad.zip"
        with zipfile.ZipFile(archive,"w") as z:
            z.writestr("AIAnnotation/../unexpected","no")
        for h in ("0"*64,sha256(archive.read_bytes()).hexdigest()):
            with self.assertRaises(ValueError):
                updates.extract(archive,self.root/"payload",h)
        self.assertFalse((self.root/"payload").exists())

    def test_version(self):
        self.assertGreater(updates.version("v1.10.0"),updates.version("v1.9.1"))
        with self.assertRaises(ValueError):
            updates.version("v1.0.1-rc1")
