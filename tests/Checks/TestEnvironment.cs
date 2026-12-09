using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
public sealed class TestEnvironment:IWebHostEnvironment
{
 public string ApplicationName{get;set;}="Checks";
 public string EnvironmentName{get;set;}="Test";
 public string ContentRootPath{get;set;}=AppContext.BaseDirectory;
 public IFileProvider ContentRootFileProvider{get;set;}=new NullFileProvider();
 public string WebRootPath{get;set;}="";
 public IFileProvider WebRootFileProvider{get;set;}=new NullFileProvider();
}
