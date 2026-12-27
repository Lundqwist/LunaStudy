namespace LunaStudy.Core;

/// <summary>
/// Made-up answers for comic relief. Each session question gets one, on top of its real options.
/// </summary>
public static class SillyAnswers
{
    public static readonly IReadOnlyList<string> All =
    [
        "A moderately anxious llama in a hard hat",
        "Ask the office fern and follow its leaves",
        "Azure Toaster Premium, now with two bread slots",
        "Bury the server in the garden and water it twice a week",
        "Seventeen pigeons sharing one very long trench coat",
        "Microsoft Entra Grandma, who knows everyone by their shoes",
        "Turn it off, then whisper it back on",
        "A region located entirely inside a jar of pickles",
        "Hire a wizard on a three-year reserved instance",
        "The Cheese Availability Zone",
        "Fax the whole database to the moon",
        "Azure Interpretive Dance Service",
        "A penguin with Owner rights on the subscription",
        "Store the backups in a sock drawer (geo-redundant: two drawers)",
        "Shout the password across the car park until it feels secure",
        "A hamster wheel with autoscaling hamsters",
        "Only on Tuesdays, and only if the soup is warm",
        "Sacrifice a mechanical keyboard to the cloud gods",
        "Azure Blob, but an actual blob, in a bucket",
        "Replace the firewall with a strongly worded sign",
        "The manager's horoscope",
        "A goose with a lanyard and unclear responsibilities",
        "Infrastructure as interpretive knitting",
        "Print the internet and file it alphabetically",
        "ExpressRoute by catapult",
        "A very small dragon that eats unused resources",
        "Put a resource lock on the biscuit tin and hope",
        "Zero Trust, except for Gary, who seems nice",
        "Downgrade to a potato with an Ethernet port",
        "Ask a Magic 8-Ball running in high availability",
        "The Department of Haunted Spreadsheets",
        "Three raccoons offering Platform as a Snack",
        "Scale vertically by putting the server on a taller shelf",
        "Scale horizontally by tipping the server on its side",
        "Azure Yodel Gateway",
        "A sovereign region ruled by a cat who rejects every request",
        "Multifactor authentication: a password, a cartwheel and a riddle",
        "Migrate everything by carrier snail",
        "A treasure map drawn on a napkin",
        "Cold storage, meaning the freezer next to the fish fingers",
        "Elect a new load balancer by show of hands",
        "The ancient ritual of Ctrl+Alt+Interpretive Sigh",
        "A consumption-based model where the server eats lunch",
        "Outsource it to the ghost of a 1998 modem",
        "Azure Policy written entirely in limericks",
        "Wrap the datacenter in bubble wrap",
        "A choir of dial-up tones",
        "Tag every resource 'probably fine'",
        "Deploy a scarecrow to the perimeter network",
        "The Kubernetes of the Caribbean",
        "An octopus holding eight management groups",
        "Serverless, because the server ran away to join the circus",
        "Encrypt it by reading it backwards in a silly voice",
        "A monthly budget paid in acorns",
        "Microsoft Defender for Sandwiches",
        "Wait for the data to migrate south for the winter",
        "A trebuchet with a service level agreement",
        "Ask IT, but IT is three ducks",
        "Keep it all on one floppy disk, guarded by a knight",
        "The Quantum Teapot tier",
    ];

    private const string Why = "That one is completely made up. No cloud on Earth offers it, however much we wish one did.";

    /// <summary>Gives each question one silly option, never the same twice in a session.</summary>
    public static List<Question> AddTo(IReadOnlyList<Question> questions, Random random)
    {
        var deck = QuestionBank.Shuffle(All, random);
        return questions.Select((q, i) => q with
        {
            Options =
            [
                // A question that was asked before may have one: swap it rather than stacking them.
                .. q.Options.Where(o => !o.Silly),
                new Option(deck[i % deck.Count], false, Why) { Silly = true },
            ],
        }).ToList();
    }
}
