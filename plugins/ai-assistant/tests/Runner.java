import java.nio.file.*;
import java.nio.charset.StandardCharsets;
import java.util.*;
import java.net.*;
import java.net.http.*;
import java.time.Duration;
import com.google.gson.*;
import org.luaj.vm2.*;
import org.luaj.vm2.lib.*;
import org.luaj.vm2.lib.jse.*;

/** Test host: same LuaJ 3.0.1 as CyIME, restricted require and no OS/IO/Java. */
public class Runner {
  static final Gson gson=new Gson();
  static LuaValue toLua(JsonElement e) {
    if(e==null || e.isJsonNull()) return LuaValue.NIL;
    if(e.isJsonPrimitive()) {
      var p=e.getAsJsonPrimitive();
      if(p.isBoolean()) return LuaValue.valueOf(p.getAsBoolean());
      if(p.isNumber()) return LuaValue.valueOf(p.getAsDouble());
      return LuaValue.valueOf(p.getAsString());
    }
    LuaTable t=new LuaTable();
    if(e.isJsonArray()) {int i=1;for(var v:e.getAsJsonArray())t.set(i++,toLua(v));}
    else for(var entry:e.getAsJsonObject().entrySet())t.set(entry.getKey(),toLua(entry.getValue()));
    return t;
  }
  static JsonElement fromLua(LuaValue v) {
    if(v.isnil())return JsonNull.INSTANCE;
    if(v.isboolean())return new JsonPrimitive(v.toboolean());
    if(v.type()==LuaValue.TNUMBER)return new JsonPrimitive(v.todouble());
    if(v.istable()) {
      if(v.length()>0){JsonArray a=new JsonArray();for(int i=1;i<=v.length();i++)a.add(fromLua(v.get(i)));return a;}
      JsonObject o=new JsonObject();LuaValue k=LuaValue.NIL;
      while(true){Varargs n=v.next(k); k=n.arg1();if(k.isnil())break;o.add(k.tojstring(),fromLua(n.arg(2)));}return o;
    }
    return new JsonPrimitive(v.tojstring());
  }
  public static void main(String[] args)throws Exception {
    Path root=Path.of(args[0]).toAbsolutePath();
    Globals g=JsePlatform.standardGlobals();
    for(String k:List.of("io","os","luajava","dofile","loadfile","debug"))g.set(k,LuaValue.NIL);
    Map<String,LuaValue> modules=new HashMap<>();
    g.set("require",new OneArgFunction(){public LuaValue call(LuaValue n){
      String name=n.checkjstring();if(!name.matches("[A-Za-z0-9_]+"))throw new LuaError("module denied");
      return modules.computeIfAbsent(name,k->{try{return g.load(Files.readString(root.resolve("libs/"+k+".lua")),k).call();}catch(Exception e){throw new LuaError(e);}});
    }});
    LuaTable host=new LuaTable(),json=new LuaTable();
    json.set("encode",new OneArgFunction(){public LuaValue call(LuaValue v){return LuaValue.valueOf(gson.toJson(fromLua(v)));}});
    json.set("decode",new OneArgFunction(){public LuaValue call(LuaValue v){try{return toLua(JsonParser.parseString(v.checkjstring()));}catch(Exception e){return LuaValue.NIL;}}});
    host.set("json",json);
    host.set("uuid",new ZeroArgFunction(){public LuaValue call(){return LuaValue.valueOf(UUID.randomUUID().toString());}});
    g.set("host",host);
    g.set("loadPlugin",new ZeroArgFunction(){public LuaValue call(){try{return g.load(Files.readString(root.resolve("main.lua")),"main.lua").call();}catch(Exception e){throw new LuaError(e);}}});
    // Explicit local-only real HTTP transport for an integration fixture. It does
    // not emulate CyIME's Android network permission gate.
    g.set("localPost",new TwoArgFunction(){public LuaValue call(LuaValue port,LuaValue body){try{
      URI uri=URI.create("http://127.0.0.1:"+port.checkint()+"/v1/chat/completions");
      var response=HttpClient.newHttpClient().send(HttpRequest.newBuilder(uri).timeout(Duration.ofSeconds(5)).header("Content-Type","application/json").POST(HttpRequest.BodyPublishers.ofString(body.checkjstring())).build(),HttpResponse.BodyHandlers.ofString());
      LuaTable out=new LuaTable();out.set("status",response.statusCode());out.set("text",response.body());return out;
    }catch(Exception e){throw new LuaError(e);}}});
    g.load(Files.readString(Path.of(args[1])),"suite.lua").call();
  }
}
