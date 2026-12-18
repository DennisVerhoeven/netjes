using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;

public static class AccountPage
{
    public sealed record Details(string Destination);
    public sealed record Account(string Name, string Host, string Destination, string Note);
    public sealed record Delivery
    {
        [Required(ErrorMessage = "Enter a note"), StringLength(80)]
        public string Note { get; init; } = "";
    }

    public static void MapAccount(this WebApplication app, Dictionary<int, string> parcels)
    {
        var notes = new ConcurrentDictionary<string, string>();
        app.MapPageLoader("/account/details", () => Page.Props(new Details(parcels[1]))).RequireAuthorization();
        app.MapPageLoader("/account", (ClaimsPrincipal user, HttpRequest request) =>
        {
            var name = user.Identity!.Name!;
            return Page.Props(new Account(name, request.Host.ToString(), parcels[1], notes.GetValueOrDefault(name, "")));
        }).RequireAuthorization();

        app.MapAction("account.save", ([FromForm] Delivery input, ClaimsPrincipal user) =>
        {
            notes[user.Identity!.Name!] = input.Note;
            return ServerAction.Ok(input.Note);
        }).RequireAuthorization();
    }
}
