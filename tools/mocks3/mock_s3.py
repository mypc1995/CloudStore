#!/usr/bin/env python3
"""本地假 S3 服务：给云存储管家做端到端验证用。

能干什么
--------
* 列举（ListObjectsV2，含 prefix / delimiter / 分页）
* 读取（GetObject，支持 Range 区间请求）
* 上传（PutObject）、分片上传（CreateMultipartUpload / UploadPart /
  CompleteMultipartUpload / AbortMultipartUpload）
* 删除（DeleteObject）、批量删除（DeleteObjects）
* 服务端复制（CopyObject）

失败注入
--------
键名里带下列关键字，就走对应的异常分支，用来验证程序的报错与计数：

* ``fail-delete``  批量删除时该项返回失败；单独删除同样失败
* ``fail-upload``  上传（PutObject / UploadPart）返回 500，触发重试
* ``fail-forbidden``  读��时返回 403
* ``fail-batch``   批量删除请求本身返回 500，触发「逐个重删」兜底逻辑

用法::

    python mock_s3.py [端口]        # 默认 9000

启用 TLS（自签证书）::

    set MOCK_S3_TLS_PFX=证书.pfx
    set MOCK_S3_TLS_PASSWORD=口令
    python mock_s3.py 9443
"""

import datetime
import hashlib
import http.server
import os
import re
import socketserver
import ssl
import sys
import urllib.parse
import uuid

BUCKET = "demo"

# key -> {"data": bytes, "ctype": str, "etag": str, "modified": str, "meta": {}}
STORE = {}

# uploadId -> {"key": str, "parts": {partNumber: bytes}}
UPLOADS = {}

# 批量删除整体失败（由 fail-batch 键名触发）
FAIL_BATCH = False

# 把收到的请求头记到文件里，方便排查 SDK 走的是哪条签名路径
TRACE = os.environ.get("MOCK_S3_TRACE")


def trace(label, headers):
    if not TRACE:
        return
    with open(TRACE, "a", encoding="utf-8") as handle:
        handle.write(f"--- {label} ---\n")
        for name in ("x-amz-content-sha256", "content-encoding", "content-length",
                     "x-amz-decoded-content-length", "x-amz-trailer", "transfer-encoding",
                     "content-md5", "x-amz-sdk-checksum-algorithm"):
            value = headers.get(name)
            if value:
                handle.write(f"  {name}: {value}\n")


def now_iso():
    return datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.000Z")


def esc(text):
    return (text.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")
            .replace('"', "&quot;"))


def md5(data):
    return hashlib.md5(data).hexdigest()


def decode_aws_chunked(raw):
    """拆掉 aws-chunked 分帧，返回真正的载荷。

    SDK 用流式 SigV4（STREAMING-AWS4-HMAC-SHA256-PAYLOAD）时，正文是
    「长度\\r\\n数据\\r\\n」一段段拼起来的，最后还有一段签名 trailer。
    真正的 S3 服务端会把这层壳剥掉；假服务不剥就会把壳一起存下来。
    """
    out = bytearray()
    pos = 0

    while pos < len(raw):
        line_end = raw.find(b"\r\n", pos)
        if line_end < 0:
            break

        header = raw[pos:line_end]
        pos = line_end + 2

        # trailer 段：没有长度行，直接结束
        size_text = header.split(b";")[0].strip()
        if not size_text:
            break

        try:
            size = int(size_text, 16)
        except ValueError:
            break

        if size == 0:
            break

        out += raw[pos:pos + size]
        pos += size

        if raw[pos:pos + 2] == b"\r\n":
            pos += 2

    return bytes(out)


def http_date(value):
    return value.strftime("%a, %d %b %Y %H:%M:%S GMT")


class Handler(http.server.BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, fmt, *args):
        pass

    # ------------------------------------------------------------------ 工具

    def _body(self):
        length = int(self.headers.get("Content-Length", "0") or 0)
        raw = self.rfile.read(length) if length else b""

        encoding = (self.headers.get("Content-Encoding") or "").lower()
        sha = (self.headers.get("x-amz-content-sha256") or "").lower()

        if "aws-chunked" in encoding or sha.startswith("streaming-aws4-hmac-sha256-payload"):
            return decode_aws_chunked(raw)

        return raw

    def _send(self, code, body=b"", headers=None):
        self.send_response(code)
        for key, value in (headers or {}).items():
            self.send_header(key, value)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        if body:
            self.wfile.write(body)

    def _error(self, code, s3_code, message):
        xml = (f'<?xml version="1.0" encoding="UTF-8"?>'
               f'<Error><Code>{s3_code}</Code><Message>{esc(message)}</Message></Error>')
        self._send(code, xml.encode(), {"Content-Type": "application/xml"})

    def _split_path(self):
        parsed = urllib.parse.urlparse(self.path)
        query = urllib.parse.parse_qs(parsed.query, keep_blank_values=True)
        path = urllib.parse.unquote(parsed.path).lstrip("/")
        bucket, _, key = path.partition("/")
        return bucket, key, query

    def _meta_headers(self, entry):
        headers = {
            "Content-Type": entry["ctype"],
            "ETag": f'"{entry["etag"]}"',
            "Last-Modified": http_date(entry["modified"]),
            "Accept-Ranges": "bytes",
        }
        for name, value in entry["meta"].items():
            headers[f"x-amz-meta-{name}"] = value
        return headers

    # ------------------------------------------------------------------ GET

    def do_GET(self):
        bucket, key, query = self._split_path()

        if not bucket:
            return self._list_buckets()

        if not key:
            if "list-type" in query:
                return self._list_objects(bucket, query)
            return self._send(200, b"", {"Content-Type": "application/xml"})

        entry = STORE.get(key)
        if entry is None:
            return self._error(404, "NoSuchKey", "The specified key does not exist.")

        if "fail-forbidden" in key:
            return self._error(403, "AccessDenied", "Access Denied (injected)")

        data = entry["data"]
        headers = self._meta_headers(entry)

        rng = self.headers.get("Range")
        if rng:
            m = re.match(r"bytes=(\d+)-(\d*)", rng.strip())
            if m:
                start = int(m.group(1))
                end = int(m.group(2)) if m.group(2) else len(data) - 1
                end = min(end, len(data) - 1)
                chunk = data[start:end + 1]
                headers["Content-Range"] = f"bytes {start}-{end}/{len(data)}"
                return self._send(206, chunk, headers)

        return self._send(200, data, headers)

    def do_HEAD(self):
        bucket, key, query = self._split_path()

        if not key:
            return self._send(200, b"", {"Content-Type": "application/xml"})

        entry = STORE.get(key)
        if entry is None:
            return self._error(404, "NoSuchKey", "The specified key does not exist.")

        headers = self._meta_headers(entry)
        headers["Content-Length"] = str(len(entry["data"]))
        self.send_response(200)
        for name, value in headers.items():
            self.send_header(name, value)
        self.end_headers()

    # ------------------------------------------------------------------ PUT

    def do_PUT(self):
        bucket, key, query = self._split_path()
        trace(f"PUT {key}", self.headers)
        body = self._body()

        if not key:
            return self._error(400, "InvalidRequest", "Missing key")

        # 服务端复制：CopyObject
        copy_source = self.headers.get("x-amz-copy-source")
        if copy_source:
            source_key = urllib.parse.unquote(copy_source.lstrip("/"))
            if "/" in source_key:
                source_key = source_key.split("/", 1)[1]
            src = STORE.get(source_key)
            if src is None:
                return self._error(404, "NoSuchKey", "The specified key does not exist.")
            STORE[key] = {
                "data": src["data"],
                "ctype": src["ctype"],
                "etag": md5(src["data"]),
                "modified": datetime.datetime.now(datetime.timezone.utc),
                "meta": dict(src["meta"]),
            }
            xml = (f'<?xml version="1.0" encoding="UTF-8"?>'
                   f'<CopyObjectResult><ETag>&quot;{STORE[key]["etag"]}&quot;</ETag>'
                   f'</CopyObjectResult>')
            return self._send(200, xml.encode(), {"Content-Type": "application/xml"})

        # 分片上传：UploadPart
        if "uploadId" in query and "partNumber" in query:
            upload_id = query["uploadId"][0]
            upload = UPLOADS.get(upload_id)
            if upload is None:
                return self._error(404, "NoSuchUpload", "The specified upload does not exist.")

            if "fail-upload" in key:
                return self._error(500, "InternalError", "Injected upload failure")

            part_number = int(query["partNumber"][0])
            upload["parts"][part_number] = body
            return self._send(200, b"", {"ETag": f'"{md5(body)}"'})

        # 普通上传：PutObject
        if "fail-upload" in key:
            return self._error(500, "InternalError", "Injected upload failure")

        meta = {}
        for name, value in self.headers.items():
            if name.lower().startswith("x-amz-meta-"):
                meta[name.lower()[len("x-amz-meta-"):]] = value

        STORE[key] = {
            "data": body,
            "ctype": self.headers.get("Content-Type", "application/octet-stream"),
            "etag": md5(body),
            "modified": datetime.datetime.now(datetime.timezone.utc),
            "meta": meta,
        }
        return self._send(200, b"", {"ETag": f'"{STORE[key]["etag"]}"'})

    # ------------------------------------------------------------------ POST

    def do_POST(self):
        bucket, key, query = self._split_path()
        body = self._body()

        # 批量删除：DeleteObjects
        if not key and "delete" in query:
            return self._delete_objects(body)

        # 发起分片上传：CreateMultipartUpload
        if key and "uploads" in query:
            upload_id = uuid.uuid4().hex
            UPLOADS[upload_id] = {"key": key, "parts": {}}
            xml = (f'<?xml version="1.0" encoding="UTF-8"?>'
                   f'<InitiateMultipartUploadResult><Bucket>{esc(bucket)}</Bucket>'
                   f'<Key>{esc(key)}</Key><UploadId>{upload_id}</UploadId>'
                   f'</InitiateMultipartUploadResult>')
            return self._send(200, xml.encode(), {"Content-Type": "application/xml"})

        # 完成分片上传：CompleteMultipartUpload
        if key and "uploadId" in query:
            upload_id = query["uploadId"][0]
            upload = UPLOADS.pop(upload_id, None)
            if upload is None:
                return self._error(404, "NoSuchUpload", "The specified upload does not exist.")

            numbers = [int(n) for n in re.findall(rb"<PartNumber>(\d+)</PartNumber>", body)]
            numbers.sort()
            parts = upload["parts"]
            if numbers != list(range(1, len(numbers) + 1)):
                return self._error(400, "InvalidPartOrder", "Parts must be in ascending order")

            merged = b"".join(parts[n] for n in numbers)
            STORE[key] = {
                "data": merged,
                "ctype": self.headers.get("Content-Type", "application/octet-stream"),
                "etag": md5(merged),
                "modified": datetime.datetime.now(datetime.timezone.utc),
                "meta": {},
            }
            xml = (f'<?xml version="1.0" encoding="UTF-8"?>'
                   f'<CompleteMultipartUploadResult><Location>http://127.0.0.1/{esc(bucket)}/{esc(key)}</Location>'
                   f'<Bucket>{esc(bucket)}</Bucket><Key>{esc(key)}</Key>'
                   f'<ETag>&quot;{STORE[key]["etag"]}&quot;</ETag>'
                   f'</CompleteMultipartUploadResult>')
            return self._send(200, xml.encode(), {"Content-Type": "application/xml"})

        return self._error(400, "InvalidRequest", "Unsupported POST")

    def _delete_objects(self, body):
        global FAIL_BATCH

        keys = re.findall(rb"<Key>(.*?)</Key>", body, re.S)
        keys = [k.decode("utf-8") for k in keys]

        if any("fail-batch" in k for k in keys):
            FAIL_BATCH = True

        if FAIL_BATCH:
            FAIL_BATCH = False
            return self._error(500, "InternalError", "Injected batch failure")

        deleted = []
        errors = []

        for key in keys:
            if "fail-delete" in key:
                errors.append((key, "AccessDenied", "Delete failed (injected)"))
                continue
            STORE.pop(key, None)
            deleted.append(key)

        chunks = ['<?xml version="1.0" encoding="UTF-8"?>', "<DeleteResult>"]
        for key in deleted:
            chunks.append(f"<Deleted><Key>{esc(key)}</Key></Deleted>")
        for key, code, message in errors:
            chunks.append(f"<Error><Key>{esc(key)}</Key><Code>{code}</Code>"
                          f"<Message>{esc(message)}</Message></Error>")
        chunks.append("</DeleteResult>")

        return self._send(200, "".join(chunks).encode(), {"Content-Type": "application/xml"})

    # ------------------------------------------------------------------ DELETE

    def do_DELETE(self):
        bucket, key, query = self._split_path()

        # 放弃分片上传：AbortMultipartUpload
        if key and "uploadId" in query:
            UPLOADS.pop(query["uploadId"][0], None)
            return self._send(204)

        if not key:
            return self._error(400, "InvalidRequest", "Missing key")

        if "fail-delete" in key:
            return self._error(403, "AccessDenied", "Delete failed (injected)")

        STORE.pop(key, None)
        return self._send(204)

    # ------------------------------------------------------------------ 列举

    def _list_buckets(self):
        xml = ('<?xml version="1.0" encoding="UTF-8"?>'
               '<ListAllMyBucketsResult xmlns="http://s3.amazonaws.com/doc/2006-03-01/">'
               '<Owner><ID>mock</ID><DisplayName>mock</DisplayName></Owner>'
               f'<Buckets><Bucket><Name>{BUCKET}</Name>'
               '<CreationDate>2024-01-01T00:00:00.000Z</CreationDate></Bucket></Buckets>'
               '</ListAllMyBucketsResult>')
        self._send(200, xml.encode(), {"Content-Type": "application/xml"})

    def _list_objects(self, bucket, query):
        prefix = query.get("prefix", [""])[0]
        delimiter = query.get("delimiter", [""])[0]
        max_keys = int(query.get("max-keys", ["1000"])[0])
        token = query.get("continuation-token", [None])[0]

        matched = sorted(k for k in STORE if k.startswith(prefix))
        prefixes = set()

        if delimiter:
            tail_keys = []
            for key in matched:
                tail = key[len(prefix):]
                if delimiter in tail:
                    prefixes.add(prefix + tail.split(delimiter, 1)[0] + delimiter)
                else:
                    tail_keys.append(key)
            matched = tail_keys

        start = 0
        if token:
            for index, key in enumerate(matched):
                if f"c{index}" == token:
                    start = index + 1
                    break

        page = matched[start:start + max_keys]
        truncated = len(matched) > start + max_keys
        next_token = f"c{start + max_keys}" if truncated else None

        chunks = [
            '<?xml version="1.0" encoding="UTF-8"?>',
            '<ListBucketResult xmlns="http://s3.amazonaws.com/doc/2006-03-01/">',
            f'<Name>{esc(bucket)}</Name>',
            f'<Prefix>{esc(prefix)}</Prefix>',
            f'<MaxKeys>{max_keys}</MaxKeys>',
            f'<KeyCount>{len(page) + len(prefixes)}</KeyCount>',
            f'<IsTruncated>{"true" if truncated else "false"}</IsTruncated>',
        ]
        for common in sorted(prefixes):
            chunks.append(f'<CommonPrefixes><Prefix>{esc(common)}</Prefix></CommonPrefixes>')
        for key in page:
            entry = STORE[key]
            chunks.append(
                f'<Contents><Key>{esc(key)}</Key>'
                f'<LastModified>{now_iso()}</LastModified>'
                f'<ETag>&quot;{entry["etag"]}&quot;</ETag>'
                f'<Size>{len(entry["data"])}</Size>'
                '<StorageClass>STANDARD</StorageClass>'
                '</Contents>'
            )
        if next_token:
            chunks.append(f'<NextContinuationToken>{next_token}</NextContinuationToken>')
        chunks.append('</ListBucketResult>')

        self._send(200, "".join(chunks).encode(), {"Content-Type": "application/xml"})


if __name__ == "__main__":
    port = int(sys.argv[1]) if len(sys.argv) > 1 else 9000
    socketserver.ThreadingTCPServer.allow_reuse_address = True
    with socketserver.ThreadingTCPServer(("127.0.0.1", port), Handler) as httpd:

        pfx = os.environ.get("MOCK_S3_TLS_PFX")
        cert_file = os.environ.get("MOCK_S3_TLS_CERT")
        key_file = os.environ.get("MOCK_S3_TLS_KEY")

        if cert_file and key_file:
            # PEM 方式：.NET 导出的 PFX 里私钥是微软 CSP 格式，
            # OpenSSL 3 读不了（key values mismatch），所以统一用 PEM。
            context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
            context.load_cert_chain(cert_file, key_file)
            httpd.socket = context.wrap_socket(httpd.socket, server_side=True)
            print(f"mock s3 (TLS) on https://127.0.0.1:{port}", flush=True)
        elif pfx:
            context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
            context.load_cert_chain(pfx, os.environ.get("MOCK_S3_TLS_PASSWORD") or None)
            httpd.socket = context.wrap_socket(httpd.socket, server_side=True)
            print(f"mock s3 (TLS) on https://127.0.0.1:{port}", flush=True)
        else:
            print(f"mock s3 on http://127.0.0.1:{port}", flush=True)

        httpd.serve_forever()
