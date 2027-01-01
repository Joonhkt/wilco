using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Wilco.Api.Auth;

namespace Wilco.Api.Tests.Auth;

/// <summary>A person whose claims, when they are read, call <paramref name="read" />: the exact moment at which a test ends the request.</summary>
internal sealed class ReadPrincipal(Action read) : ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "alice")], "test"))
{
    public override IEnumerable<Claim> Claims
    {
        get
        {
            read();
            return base.Claims;
        }
    }
}

/// <summary>A job started during a request never reads that request's context once it has been returned to the server (otherwise ObjectDisposedException).</summary>
[TestFixture]
public sealed class LiveHttpContextAccessorTests
{
    [Test]
    public void HttpContext_WhenTheRequestIsLive_ShouldReturnIt()
    {
        var context = new DefaultHttpContext();
        var accessor = new LiveHttpContextAccessor { HttpContext = context };

        Assert.That(accessor.HttpContext, Is.SameAs(context));
    }

    [Test]
    public void HttpContext_WhenTheServerHasAlreadyDisposedIt_ShouldReturnNull()
    {
        var context = new DefaultHttpContext();
        var accessor = new LiveHttpContextAccessor { HttpContext = context };
        context.Uninitialize();

        Assert.That(accessor.HttpContext, Is.Null);
    }

    // Request returned between the accessor check and the read (server thread): read as "no request", never an exception.
    [Test]
    public void ReadLive_WhenTheRequestIsDisposedWhileReading_ShouldReturnTheDefault()
    {
        var accessor = new LiveHttpContextAccessor();
        var request = new DefaultHttpContext { Request = { Method = HttpMethods.Get } };
        accessor.HttpContext = request;

        var read = accessor.ReadLive(c =>
        {
            request.Uninitialize();
            return HttpMethods.IsGet(c.Request.Method);
        });

        Assert.That(read, Is.False);
    }

    // The same for who asks: the job goes on.
    [Test]
    public void CurrentUser_WhenTheRequestIsAlreadyDisposed_ShouldBeTheApplicationItself()
    {
        var context = new DefaultHttpContext();
        var users = new CurrentUserAccessor(new HttpContextAccessor { HttpContext = context });
        context.Uninitialize();

        Assert.That(users.Current, Is.SameAs(AppUser.System));
    }

    [Test]
    public void CurrentUser_WhenTheRequestIsDisposedWhileReading_ShouldBeTheSystem()
    {
        var request = new DefaultHttpContext();
        request.User = new ReadPrincipal(request.Uninitialize);
        var users = new CurrentUserAccessor(new LiveHttpContextAccessor { HttpContext = request });

        Assert.That(users.Current, Is.EqualTo(AppUser.System));
    }

    [Test]
    public void ReadLive_WhenTheRequestIsLive_ShouldReadIt()
    {
        var accessor = new LiveHttpContextAccessor { HttpContext = new DefaultHttpContext { Request = { Method = HttpMethods.Get } } };

        Assert.That(accessor.ReadLive(c => HttpMethods.IsGet(c.Request.Method)), Is.True);
    }
}
