using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using PermitCore;
using Xunit;
namespace PermitCore.Tests {
 public class FloatingContractTests {
  public static IEnumerable<object[]> Cases(){using var json=JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"test-vectors/http-contract.json")));foreach(var row in json.RootElement.GetProperty("floatingCases").EnumerateArray().Concat(json.RootElement.GetProperty("operationCases").EnumerateArray()))yield return new object[]{row.GetRawText()};}
  [Theory][MemberData(nameof(Cases))]
  public async Task SharedFloatingContract(string json){
   using var document=JsonDocument.Parse(json);var v=document.RootElement;string operation=v.GetProperty("operation").GetString();var transport=new Fixture(v.GetProperty("status").GetInt32(),v.GetProperty("body").GetString());
   var client=new PermitCoreClient("https://sdk.example.invalid",transport,false);
   if(operation=="meter"){var meta=PermitCore.Json.Parse(v.GetProperty("meta").GetRawText()) as Dictionary<string,object>;Assert.Equal(v.GetProperty("expectedReleased").GetBoolean(),await client.MeterAsync("QA-METER-KEY","qa_export",v.GetProperty("quantity").GetInt32(),meta));Assert.Single(transport.Requests);}
   else if(operation=="deactivate"){Assert.Equal(v.GetProperty("expectedReleased").GetBoolean(),await client.DeactivateAsync("qa-tenant","QA-DEVICE-KEY","11111111-2222-3333-4444-555555555555"));Assert.Single(transport.Requests);}
   else if(operation=="checkin"){Assert.Equal(v.GetProperty("expectedReleased").GetBoolean(),await client.TryCheckinAsync("qa-floating-token"));await client.CheckinAsync("qa-floating-token");Assert.Equal(2,transport.Requests.Count);}
   else{var result=operation=="checkout"?await client.CheckoutAsync("QA-FLOAT-KEY","qa-device","QA desktop"):await client.HeartbeatAsync("qa-floating-token");Assert.Equal(v.GetProperty("expectedSuccess").GetBoolean(),result.Success);Assert.Equal(v.GetProperty("expectedErrorCode").GetString(),result.ErrorCode??"");if(result.Success){Assert.Equal("qa-floating-token",result.SessionToken);Assert.False(string.IsNullOrEmpty(result.ExpiresAt));}else{Assert.Null(result.SessionToken);Assert.Null(result.ExpiresAt);}Assert.Equal(operation=="heartbeat" && v.GetProperty("status").GetInt32()>=500 ? 3 : 1, transport.Requests.Count);}
   foreach(var request in transport.Requests){Assert.Equal(operation=="meter"?"https://sdk.example.invalid/api/v1/meter":operation=="deactivate"?"https://sdk.example.invalid/api/v1/portal/qa-tenant/deactivate":"https://sdk.example.invalid/api/v1/float/"+operation,request.url);using var body=JsonDocument.Parse(request.body);if(operation=="meter"){Assert.True(JsonElement.DeepEquals(v.GetProperty("request"),body.RootElement));}else if(operation=="deactivate"){Assert.Equal(2,body.RootElement.EnumerateObject().Count());Assert.Equal("QA-DEVICE-KEY",body.RootElement.GetProperty("licenseKey").GetString());Assert.Equal("11111111-2222-3333-4444-555555555555",body.RootElement.GetProperty("activationId").GetString());}else if(operation=="checkout"){Assert.Equal(3,body.RootElement.EnumerateObject().Count());Assert.Equal("QA-FLOAT-KEY",body.RootElement.GetProperty("licenseKey").GetString());Assert.Equal("qa-device",body.RootElement.GetProperty("deviceId").GetString());Assert.Equal("QA desktop",body.RootElement.GetProperty("deviceName").GetString());}else{Assert.Single(body.RootElement.EnumerateObject());Assert.Equal("qa-floating-token",body.RootElement.GetProperty("sessionToken").GetString());}}
  }
  [Fact]
  public async Task ActualConnectionRefusalFailsClosed() {
   using var reserved=new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream,System.Net.Sockets.ProtocolType.Tcp);
   reserved.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback,0));
   using var transport=new NetworkFixture();
   var client=new PermitCoreClient("http://127.0.0.1:"+((System.Net.IPEndPoint)reserved.LocalEndPoint).Port,transport,false);
   foreach(var result in new[]{await client.CheckoutAsync("QA-FLOAT-KEY","qa-device"),await client.HeartbeatAsync("qa-floating-token")}){
    Assert.False(result.Success);Assert.Equal("RequestFailed",result.ErrorCode);Assert.Null(result.SessionToken);Assert.Null(result.ExpiresAt);
   }
   Assert.False(await client.MeterAsync("QA-METER-KEY","qa_export"));Assert.False(await client.DeactivateAsync("qa-tenant","QA-DEVICE-KEY","11111111-2222-3333-4444-555555555555"));Assert.False(await client.TryCheckinAsync("qa-floating-token"));await client.CheckinAsync("qa-floating-token");
  }
  private sealed class NetworkFixture:IPermitCoreTransport,IDisposable {
   private readonly System.Net.Http.HttpClient http=new System.Net.Http.HttpClient {Timeout=TimeSpan.FromSeconds(1)};
   public async Task<TransportResponse> GetAsync(string url,int timeoutSeconds) {try{using var r=await http.GetAsync(url);return new TransportResponse(true,(int)r.StatusCode,await r.Content.ReadAsStringAsync());}catch{return new TransportResponse(false,0,"");}}
   public async Task<TransportResponse> PostAsync(string url,string body,int timeoutSeconds) {try{using var content=new System.Net.Http.StringContent(body,System.Text.Encoding.UTF8,"application/json");using var r=await http.PostAsync(url,content);return new TransportResponse(true,(int)r.StatusCode,await r.Content.ReadAsStringAsync());}catch{return new TransportResponse(false,0,"");}}
   public void Dispose(){http.Dispose();}
  }
  private sealed class Fixture:IPermitCoreTransport {
   private readonly int status;private readonly string body;
   internal readonly List<(string url,string body)> Requests=new List<(string,string)>();
   internal Fixture(int status,string body){this.status=status;this.body=body;}
   public Task<TransportResponse> GetAsync(string url,int timeoutSeconds)=>throw new Exception("Floating must not fetch a nonce/key");
   public Task<TransportResponse> PostAsync(string url,string jsonBody,int timeoutSeconds){Requests.Add((url,jsonBody));return Task.FromResult(new TransportResponse(true,status,body));}
  }
 }
}
