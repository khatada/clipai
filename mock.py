from http.server import BaseHTTPRequestHandler,ThreadingHTTPServer
import json
class Handler(BaseHTTPRequestHandler):
 def do_POST(self):
  data=json.loads(self.rfile.read(int(self.headers.get('content-length',0))) or b'{}')
  body=json.dumps(data.get('messages',[]),ensure_ascii=False)
  print(self.path,body[:200],flush=True)
  answer="画像" if 'image/png' in body else "回答" if "質問" in body or '8CEA' in body.upper() else "@@\n-原文\n+修正"
  base=dict(id='msg_test',type='message',role='assistant',content=[],model='claude-sonnet-4-6',stop_reason=None,stop_sequence=None,usage=dict(input_tokens=10,output_tokens=1))
  self.send_response(200)
  if data.get('stream'):
   self.send_header("Content-Type","text/event-stream")
   self.end_headers()
   def emit(name,**kw):
    self.wfile.write(('event: '+name+'\ndata: '+json.dumps(dict(type=name,**kw))+'\n\n').encode())
   emit('message_start',message=base)
   emit('content_block_start',index=0,content_block=dict(type='text',text=''))
   emit('content_block_delta',index=0,delta=dict(type='text_delta',text=answer))
   emit('content_block_stop',index=0)
   emit('message_delta',delta=dict(stop_reason='end_turn',stop_sequence=None),usage=dict(output_tokens=10))
   emit('message_stop')
  else:
   self.send_header("Content-Type","application/json")
   self.end_headers()
   base.update(content=[dict(type='text',text=answer)],stop_reason='end_turn')
   self.wfile.write(json.dumps(base).encode())
ThreadingHTTPServer(('127.0.0.1',17389),Handler).serve_forever()
