import http from 'node:http';
import { existsSync } from 'node:fs';

const server = http.createServer(async (req, res) => {
  if (req.headers['x-netjes-token'] !== process.env.NETJES_TOKEN) {
    res.writeHead(403).end();
    return;
  }
  if (req.url === '/health') {
    res.writeHead(200).end();
    return;
  }
  const chunks = [];
  for await (const chunk of req) chunks.push(chunk);
  const input = JSON.parse(Buffer.concat(chunks).toString('utf8'));
  if (req.url === '/render') {
    res.writeHead(200, { 'content-type': 'text/html' }).end('<!doctype html><html><body>Post</body></html>');
  } else if (![
    'app/posts/[slug]/opengraph-image.tsx', 'app/posts/[slug]/twitter-image.tsx',
    'app/[id]/opengraph-image.tsx', 'app/[slug]/opengraph-image.tsx',
    'app/[lang]/posts/[slug]/opengraph-image.tsx',
  ].includes(input.file)) {
    res.writeHead(404).end();
  } else if (req.url === '/image-info') {
    if (existsSync('fail-image-info')) {
      res.writeHead(500).end();
      return;
    }
    res.writeHead(200, { 'content-type': 'application/json' }).end(JSON.stringify({
      width: 320, height: 180, alt: 'A share card', contentType: 'image/png',
    }));
  } else if (req.url === '/image') {
    const png = Buffer.alloc(33);
    Buffer.from('89504e470d0a1a0a', 'hex').copy(png);
    png.writeUInt32BE(13, 8);
    png.write('IHDR', 12);
    png.writeUInt32BE(320, 16);
    png.writeUInt32BE(180, 20);
    const key = input.file.includes('[id]') ? 'id' : 'slug';
    const parameters = input.file.includes('[lang]') ? 'lang,slug' : key;
    const titleKey = existsSync('custom-image-props') ? 'custom_Title' : 'title';
    if (Object.keys(input).sort().join(',') !== 'file,params,props'
        || Object.keys(input.params).sort().join(',') !== parameters || input.params[key] !== 'welcome'
        || (Object.keys(input.props).length !== 0 && Object.keys(input.props).join(',') !== titleKey)
        || (titleKey === 'custom_Title' && typeof input.props[titleKey] !== 'string')) {
      res.writeHead(400).end();
      return;
    }
    const title = input.props[titleKey];
    res.writeHead(200, { 'content-type': 'image/png' }).end(typeof title === 'string'
      ? Buffer.concat([png, Buffer.from(title)])
      : png);
  } else {
    res.writeHead(404).end();
  }
});

server.listen(0, '127.0.0.1', () => {
  process.stdout.write(`NETJES_READY ${JSON.stringify({ port: server.address().port, viteOrigin: null })}\n`);
});
process.stdin.resume();
process.stdin.on('end', () => server.close());
