# Local server for the warp VFX lab (loopback only). Experimental: nothing here ships with the mod.
# GET  /                      -> tools/vfx-lab/index.html
# GET  /plates/<file>         -> planning/vfx-lab/plates/<file>
# GET  /core/<file>           -> mod/SubspaceDrive/Shaders/subspace/<file> (the game's field core, compiled by the lab as GLSL)
# POST /save?name=x           -> planning/vfx-lab/previews/<x>.png|jpg (posted image)
# POST /frame?seq=s&i=n       -> planning/vfx-lab/previews/seq/<s>/<n>.jpg
import http.server, os, sys, urllib.parse

repo = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
here = os.path.dirname(os.path.abspath(__file__))
plates = os.path.join(repo, 'planning', 'vfx-lab', 'plates')
out = os.path.join(repo, 'planning', 'vfx-lab', 'previews')
shaders = os.path.join(repo, 'mod', 'SubspaceDrive', 'Shaders', 'subspace')


def clean(v):
    return ''.join(c for c in v if c.isalnum() or c in '-_')


class H(http.server.SimpleHTTPRequestHandler):
    def log_message(self, *a): pass

    def do_GET(self):
        p = urllib.parse.unquote(urllib.parse.urlparse(self.path).path)
        f = None
        if p in ('/', '/index.html'): f = os.path.join(here, 'index.html')
        elif p.startswith('/plates/'): f = os.path.join(plates, clean(p[8:].replace('.png', '')) + '.png')
        elif p.startswith('/core/'): f = os.path.join(shaders, clean(p[6:].replace('.hlsli', '')) + '.hlsli')
        if not f or not os.path.isfile(f):
            self.send_error(404); return
        data = open(f, 'rb').read()
        self.send_response(200)
        self.send_header('Content-Type', 'text/html' if f.endswith('.html') else 'text/plain' if f.endswith('.hlsli') else 'image/png')
        self.send_header('Cache-Control', 'no-store')
        self.send_header('Content-Length', str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_POST(self):
        u = urllib.parse.urlparse(self.path)
        q = urllib.parse.parse_qs(u.query)
        body = self.rfile.read(int(self.headers['Content-Length']))
        if u.path == '/frame':
            d = os.path.join(out, 'seq', clean(q['seq'][0]))
            os.makedirs(d, exist_ok=True)
            f = os.path.join(d, '%04d.jpg' % int(q['i'][0]))
        else:
            os.makedirs(out, exist_ok=True)
            f = os.path.join(out, clean(q.get('name', ['preview'])[0]) + ('.jpg' if body[:2] == b'\xff\xd8' else '.png'))
        open(f, 'wb').write(body)
        self.send_response(200); self.end_headers(); self.wfile.write(b'ok')


port = int(sys.argv[1]) if len(sys.argv) > 1 else 8767
http.server.ThreadingHTTPServer(('127.0.0.1', port), H).serve_forever()
