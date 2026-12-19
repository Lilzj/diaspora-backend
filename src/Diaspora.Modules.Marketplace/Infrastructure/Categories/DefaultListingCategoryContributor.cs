using Diaspora.Modules.Marketplace.Extensibility.Categories;

namespace Diaspora.Modules.Marketplace.Infrastructure.Categories;

/// <summary>
/// The commerce taxonomy the platform ships with.
/// <para>
/// <b>An implementation of <see cref="IListingCategoryContributor"/> and nothing more special than
/// one.</b> It has no privileged position: a deployment serving a market this list does not fit
/// ships its own contributor and its categories appear beside these, and one that wants a different
/// taxonomy entirely can retire every node here through the catalogue API without a code change.
/// </para>
/// <para>
/// <b>The order is not alphabetical, and that is deliberate.</b> The departments diaspora members
/// actually trade in — phones, furniture, baby things, food — lead, because a category list is a
/// browse surface before it is a taxonomy, and the first six tiles decide whether somebody keeps
/// scrolling.
/// </para>
/// <para>
/// Two departments in the brief are declared and deliberately shallow. <c>Tickets</c> and
/// <c>Digital Goods</c> are future-ready: they exist so a listing can be filed correctly the day
/// somebody lists one, and neither carries subcategories because guessing at a structure nobody has
/// used yet produces a tree that has to be unpicked later. <c>Real Estate</c> is present as a single
/// node for the same reason, and is the seam a future Housing module claims rather than a taxonomy
/// this module intends to grow.
/// </para>
/// </summary>
public sealed class DefaultListingCategoryContributor : IListingCategoryContributor
{
    public string Source => "Platform";

    public IEnumerable<ListingCategorySeed> GetCategories()
    {
        foreach (var seed in Electronics())
        {
            yield return seed;
        }

        foreach (var seed in HomeAndLiving())
        {
            yield return seed;
        }

        foreach (var seed in Vehicles())
        {
            yield return seed;
        }

        foreach (var seed in PersonalAndFamily())
        {
            yield return seed;
        }

        foreach (var seed in LeisureAndOther())
        {
            yield return seed;
        }
    }

    private static IEnumerable<ListingCategorySeed> Electronics()
    {
        yield return new ListingCategorySeed
        {
            Key = "electronics",
            Name = "Electronics",
            Description = "Phones, computers, audio and everything with a plug.",
            IconKey = "device",
            Order = 10
        };

        yield return Child("mobile-phones", "Mobile phones", "electronics", 11);
        yield return Child("computers", "Computers & laptops", "electronics", 12);
        yield return Child("tablets", "Tablets & E-readers", "electronics", 13);
        yield return Child("audio", "Audio & headphones", "electronics", 14);
        yield return Child("tv-video", "TV & video", "electronics", 15);
        yield return Child("cameras", "Cameras & photography", "electronics", 16);
        yield return Child("gaming", "Gaming & consoles", "electronics", 17);
        yield return Child("electronics-accessories", "Chargers & accessories", "electronics", 18);
    }

    private static IEnumerable<ListingCategorySeed> HomeAndLiving()
    {
        yield return new ListingCategorySeed
        {
            Key = "furniture",
            Name = "Furniture",
            Description = "Everything for a room, from a sofa to a shelf.",
            IconKey = "sofa",
            Order = 20
        };

        yield return Child("living-room", "Living room", "furniture", 21);
        yield return Child("bedroom", "Bedroom", "furniture", 22);
        yield return Child("kitchen-dining", "Kitchen & dining", "furniture", 23);
        yield return Child("office-furniture", "Desks & office", "furniture", 24);
        yield return Child("storage", "Storage & shelving", "furniture", 25);

        yield return new ListingCategorySeed
        {
            Key = "home-appliances",
            Name = "Home appliances",
            Description = "Washing machines, fridges, cookers and small appliances.",
            IconKey = "appliance",
            Order = 30
        };

        yield return Child("large-appliances", "Large appliances", "home-appliances", 31);
        yield return Child("small-appliances", "Small appliances", "home-appliances", 32);
        yield return Child("kitchenware", "Kitchenware & cookware", "home-appliances", 33);

        yield return new ListingCategorySeed
        {
            Key = "home-garden",
            Name = "Home & garden",
            Description = "Tools, décor, bedding and everything outdoors.",
            IconKey = "home",
            Order = 40
        };

        yield return Child("tools-diy", "Tools & DIY", "home-garden", 41);
        yield return Child("garden", "Garden & outdoor", "home-garden", 42);
        yield return Child("home-decor", "Décor & textiles", "home-garden", 43);
    }

    private static IEnumerable<ListingCategorySeed> Vehicles()
    {
        yield return new ListingCategorySeed
        {
            Key = "vehicles",
            Name = "Vehicles",
            Description = "Cars, motorcycles, bicycles and parts.",
            IconKey = "car",
            Order = 50
        };

        yield return Child("cars", "Cars", "vehicles", 51);
        yield return Child("motorcycles", "Motorcycles & scooters", "vehicles", 52);
        yield return Child("bicycles", "Bicycles", "vehicles", 53);
        yield return Child("vehicle-parts", "Parts & accessories", "vehicles", 54);
        yield return Child("commercial-vehicles", "Vans & commercial", "vehicles", 55);

        // A single node, on purpose. Housing is a module, not a marketplace department, and a
        // three-level property taxonomy here would be one that has to be unpicked the day it lands.
        yield return new ListingCategorySeed
        {
            Key = "real-estate",
            Name = "Property",
            Description = "Rooms, flats and land. A future Housing module will take this over.",
            IconKey = "building",
            Order = 60
        };
    }

    private static IEnumerable<ListingCategorySeed> PersonalAndFamily()
    {
        yield return new ListingCategorySeed
        {
            Key = "clothing",
            Name = "Clothing & fashion",
            Description = "Womenswear, menswear, shoes and bags.",
            IconKey = "shirt",
            Order = 70
        };

        yield return Child("womens-clothing", "Womenswear", "clothing", 71);
        yield return Child("mens-clothing", "Menswear", "clothing", 72);
        yield return Child("shoes", "Shoes", "clothing", 73);
        yield return Child("bags-accessories", "Bags & accessories", "clothing", 74);
        yield return Child("traditional-wear", "Traditional & cultural wear", "clothing", 75);

        yield return new ListingCategorySeed
        {
            Key = "beauty",
            Name = "Beauty & personal care",
            Description = "Hair, skincare, fragrance and grooming.",
            IconKey = "sparkle",
            Order = 80
        };

        yield return Child("hair", "Hair & wigs", "beauty", 81);
        yield return Child("skincare", "Skincare & cosmetics", "beauty", 82);
        yield return Child("fragrance", "Fragrance", "beauty", 83);

        yield return new ListingCategorySeed
        {
            Key = "baby-products",
            Name = "Baby & child",
            Description = "Prams, cots, clothes and everything for small children.",
            IconKey = "baby",
            Order = 90
        };

        yield return Child("baby-gear", "Prams & car seats", "baby-products", 91);
        yield return Child("baby-clothing", "Baby & children's clothing", "baby-products", 92);
        yield return Child("nursery", "Nursery & furniture", "baby-products", 93);

        yield return new ListingCategorySeed
        {
            Key = "toys",
            Name = "Toys & games",
            IconKey = "toy",
            Order = 100
        };
    }

    private static IEnumerable<ListingCategorySeed> LeisureAndOther()
    {
        yield return new ListingCategorySeed
        {
            Key = "books",
            Name = "Books & media",
            Description = "Books, textbooks, music and film.",
            IconKey = "book",
            Order = 110
        };

        yield return Child("textbooks", "Textbooks & study", "books", 111);
        yield return Child("music-film", "Music & film", "books", 112);

        yield return new ListingCategorySeed
        {
            Key = "sports",
            Name = "Sports & fitness",
            Description = "Equipment, gym gear and outdoor kit.",
            IconKey = "sport",
            Order = 120
        };

        yield return new ListingCategorySeed
        {
            Key = "food",
            Name = "Food & groceries",
            Description = "Imported staples, spices and speciality ingredients.",
            IconKey = "basket",
            Order = 130
        };

        yield return Child("imported-groceries", "Imported groceries", "food", 131);
        yield return Child("spices-condiments", "Spices & condiments", "food", 132);

        yield return new ListingCategorySeed
        {
            Key = "services",
            Name = "Services",
            Description = "Repairs, tuition, catering and skilled help.",
            IconKey = "wrench",
            Order = 140
        };

        // Future-ready, and deliberately shallow. See the class summary.
        yield return new ListingCategorySeed
        {
            Key = "tickets",
            Name = "Tickets & events",
            Description = "Event and travel tickets.",
            IconKey = "ticket",
            Order = 150
        };

        yield return new ListingCategorySeed
        {
            Key = "digital-goods",
            Name = "Digital goods",
            Description = "Software, subscriptions and downloads.",
            IconKey = "download",
            Order = 160
        };

        // Last, always. A catch-all near the top is a catch-all everything ends up in.
        yield return new ListingCategorySeed
        {
            Key = "other",
            Name = "Everything else",
            IconKey = "dots",
            Order = 999
        };
    }

    private static ListingCategorySeed Child(
        string key, string name, string parentKey, int order) => new()
        {
            Key = key,
            Name = name,
            ParentKey = parentKey,
            Order = order
        };
}
