namespace BHMHockey.Api.Security;

/// <summary>
/// Passwords too widely used to accept, in two parts. Both were written out by
/// hand for this project from general knowledge of what tops every published
/// "most common passwords" ranking, plus words that are obvious for a hockey
/// app in Birmingham, Alabama. Nothing here is copied from a third-party
/// dataset, so there is no licence to carry. It is a modest list on purpose:
/// it stops the passwords a guesser tries first, not every weak one.
///
/// <see cref="Exact"/> is matched against the whole password, lower-cased.
/// <see cref="BaseWords"/> is matched against the password with any digits and
/// symbols at either end removed, so "Summer2024!", "hockey99" and "123qwerty"
/// are caught by the single entries "summer", "hockey" and "qwerty".
/// </summary>
public static class CommonPasswords
{
    public static readonly HashSet<string> Exact = new(StringComparer.Ordinal)
    {
        // "password" spelled around the rules
        "p@ssw0rd", "p@ssword", "passw0rd", "pa$$word", "pa$$w0rd", "pa55word", "pa55w0rd", "p@55w0rd",
        "p@ssw0rd1", "p@ssword1", "passw0rd1", "passw0rd!", "p@ssw0rd!", "p@ssw0rd123", "passw0rd123",
        "pass@123", "pass@1234", "pass1234word", "p4ssword", "p4ssw0rd", "password1234567890",
        "passwordpassword", "pass1word", "passw@rd", "p@$$w0rd", "pass_word", "pass-word", "pass.word",

        // keyboard walks
        "1q2w3e4r", "1q2w3e4r5t", "1q2w3e4r5t6y", "q1w2e3r4", "q1w2e3r4t5", "q1w2e3r4t5y6", "1qaz2wsx",
        "1qaz2wsx3edc", "1qazxsw2", "1qaz@wsx", "!qaz2wsx", "1qazzaq1", "zaq12wsx", "zaq1zaq1", "zaq1xsw2",
        "qazwsxedc", "qazwsx123", "qweasdzxc", "qweasd123", "123qweasd", "123qweasdzxc", "1234qwer",
        "qwer1234", "qwerty123", "qwerty1234", "qwerty12345", "123qwerty", "qwe123qwe", "qweqweqwe",
        "asdasdasd", "asd123asd", "asdf1234", "1234asdf", "asdfasdf", "asdfqwer", "qwerasdf",
        "zxcvbnm1", "zxcvbnm123", "zxcv1234", "zxcvasdf", "poiuytrewq", "lkjhgfdsa", "mnbvcxz1",
        "1q2w3e4r5", "1a2b3c4d", "a1b2c3d4", "a1b2c3d4e5", "1a2s3d4f", "a1s2d3f4", "q1q1q1q1",
        "1qaz1qaz", "2wsx3edc", "!qaz@wsx", "qawsedrf", "azertyuiop", "azerty123",

        // digits and near-digits
        "1234567890", "0987654321", "0123456789", "9876543210", "12345678910", "123456789a", "a123456789",
        "12345678a", "a12345678", "1234567a", "a1234567", "1234567q", "q1234567", "123456aa", "123456ab",
        "123456abc", "abc123456", "123456789q", "1234567890a", "1234567890q", "123456789abc",
        "11223344", "1122334455", "112233445566", "12344321", "123454321", "1234554321", "12345678987654321",
        "13579246", "135792468", "1357924680", "24681012", "2468101214", "147258369", "147852369",
        "159357456", "159753456", "741852963", "789456123", "963852741", "987654321a", "123456123456",
        "123123123a", "123321123", "123456654321", "1234567891", "12345678912", "123456789123",
        "10203040", "102030405060", "01020304", "0102030405", "00000000a", "12345678!", "123456789!",
        "1234567!", "!23456789", "a1234567890", "abc12345", "abcd1234", "1234abcd", "abc123abc",
        "abc12345678", "aa123456", "aa12345678", "aaa12345", "ab123456", "abc123456789", "abcdefg1",
        "abcdefg123", "abcdef123", "abcdef12", "abcde12345", "123abc123", "a1a2a3a4", "1a1a1a1a",

        // phrases
        "iloveyou1", "iloveyou2", "iloveyou12", "iloveyou123", "iloveyou!", "iloveu123", "ilovehockey",
        "ilovehockey1", "iloveyou143", "ihateyou1", "trustno1", "letmein1", "letmein123", "letmein!",
        "welcome1", "welcome123", "welcome!", "welcome@123", "welcome1!", "hello123", "hello1234",
        "hello12345", "helloworld", "helloworld1", "changeme1", "changeme123", "change_me", "admin123",
        "admin1234", "admin@123", "admin12345", "administrator1", "root1234", "test1234", "test12345",
        "testing123", "testtest", "tester123", "temp1234", "temp12345", "guest1234", "user1234",
        "login1234", "master123", "monkey123", "dragon123", "shadow123", "sunshine1", "princess1",
        "football1", "baseball1", "basketball1", "superman1", "batman123", "michael1", "jordan23",
        "blink182", "ncc1701d", "ncc1701e", "thx1138a", "red12345", "blue1234", "green123",
        "letmein12", "fuckyou1", "fuckyou2", "fuckyou123", "fuckoff1", "asshole1", "bullshit1",
        "whatever1", "nothing1", "secret123", "secret12", "mypassword", "mypassword1", "newpassword",
        "newpassword1", "password!", "password!!", "password.", "passwordd", "passwords", "thepassword",
        "nopassword", "yourpassword", "password@1", "password@123", "password#1", "password_1",
        "password01", "password1!", "password12", "password123", "password1234", "password12345",
        "password123!", "password2", "password99", "passpass", "passpass1", "pass1234", "pass12345",
        "pass123456", "qwertyqwerty", "zxcvbnmasdfghjkl", "money123", "summer123", "winter123",
        "spring123", "autumn123", "love1234", "lovelove", "loveyou1", "loveyou123", "iloveme1",
        "godisgood", "jesus123", "jesuschrist", "jesuschrist1", "blessed1", "family123", "freedom1",
        "america1", "usa12345", "liverpool1", "arsenal1", "chelsea1", "manutd123", "starwars1",
        "pokemon1", "pokemon123", "naruto123", "minecraft1", "minecraft123", "nintendo64", "playstation1",
        "samsung1", "samsung123", "google123", "facebook1", "facebook123", "iphone123", "computer1",
        "internet1", "killer123", "soccer123", "hockey123", "hockey1234", "hockey12", "hockey99",
        "hockey11", "hockey22", "hockey66", "hockey87", "hockey88", "hockey91", "hockey97", "icehockey",
        "icehockey1", "hockeyplayer", "hockeymom1", "hockeydad1", "hockey4life", "hockeyrules",
        "slapshot1", "hattrick1", "goalie123", "puckpuck", "bhmhockey", "bhmhockey1", "bhmhockey123",
        "rolltide1", "rolltide!", "rolltide12", "rolltide123", "rolltideroll", "wareagle1", "wareagle!",
        "wareagle12", "wareagle123", "alabama1", "alabama123", "auburn123", "birmingham1", "birmingham123",
        "bulls123", "bhmbulls", "bhmbulls1"
    };

    public static readonly HashSet<string> BaseWords = new(StringComparer.Ordinal)
    {
        // the usual suspects
        "password", "passwd", "passcode", "pass", "pwd", "word", "qwerty", "qwertyuiop", "qwertyui", "qwer",
        "qwert", "qweqwe", "qweasd", "asdf", "asdfg", "asdfgh", "asdfghjkl", "zxcv", "zxcvb", "zxcvbn",
        "zxcvbnm", "qazwsx", "qaz", "wsx", "abc", "abcd", "abcde", "abcdef", "abcdefg", "abcdefgh", "xyz",
        "aaa", "aaaa", "letmein", "letmeinnow", "welcome", "welcomeback", "hello", "hellothere", "hi",
        "iloveyou", "iloveu", "loveyou", "loveme", "love", "lover", "lovely", "ihateyou", "trustno",
        "trustnoone", "admin", "administrator", "root", "sysadmin", "superuser", "user", "username",
        "guest", "login", "signin", "logon", "test", "tester", "testing", "temp", "temporary", "tmp",
        "default", "changeme", "changeit", "secret", "private", "master", "access", "enter", "open",
        "opensesame", "unlock", "mypass", "newpass", "nopass", "god", "jesus", "jesuschrist", "heaven",
        "angel", "blessed", "faith", "family", "freedom", "liberty", "america", "usa", "money", "cash",
        "dollar", "whatever", "nothing", "something", "anything", "idontknow", "dontknow", "forgot",
        "iforgot", "remember", "none", "null", "nopassword", "fuck", "fuckyou", "fuckoff", "fucku",
        "shit", "bullshit", "asshole", "bitch", "biteme", "sexy", "hottie", "babygirl", "baby",

        // names and things near the top of every ranking
        "monkey", "dragon", "shadow", "sunshine", "princess", "superman", "batman", "spiderman", "ironman",
        "starwars", "startrek", "pokemon", "pikachu", "naruto", "minecraft", "nintendo", "playstation",
        "xbox", "samsung", "google", "facebook", "instagram", "twitter", "youtube", "apple", "iphone",
        "android", "computer", "internet", "killer", "hunter", "ranger", "tigger", "buster", "pepper",
        "ginger", "maggie", "charlie", "bailey", "buddy", "harley", "cookie", "snoopy", "peanut",
        "jordan", "michael", "jennifer", "jessica", "ashley", "amanda", "nicole", "daniel", "thomas",
        "robert", "joshua", "matthew", "andrew", "william", "george", "taylor", "austin", "dallas",
        "mustang", "corvette", "camaro", "ferrari", "porsche", "mercedes", "harleydavidson", "yamaha",
        "diamond", "silver", "golden", "purple", "orange", "yellow", "green", "blue", "black", "white",
        "red", "pink", "cheese", "chicken", "banana", "chocolate", "coffee", "pizza", "butter", "cookies",
        "matrix", "phoenix", "maverick", "thunder", "lightning", "hammer", "falcon", "eagle", "eagles",
        "tiger", "tigers", "lion", "lions", "bear", "bears", "wolf", "wolves", "cowboy", "cowboys",
        "steelers", "yankees", "lakers", "patriots", "packers", "broncos", "giants", "raiders", "braves",

        // seasons, months, days (the "Summer2024!" family)
        "spring", "summer", "autumn", "fall", "winter", "january", "february", "march", "april", "may",
        "june", "july", "august", "september", "october", "november", "december", "monday", "tuesday",
        "wednesday", "thursday", "friday", "saturday", "sunday", "today", "tomorrow", "birthday",

        // sport in general
        "football", "baseball", "basketball", "soccer", "tennis", "golf", "golfer", "liverpool", "arsenal",
        "chelsea", "manutd", "barcelona", "realmadrid",

        // this app, this sport, this city
        "hockey", "icehockey", "hockeyplayer", "hockeymom", "hockeydad", "hockeylife", "puck", "pucks",
        "goalie", "skater", "skate", "skates", "skating", "slapshot", "hattrick", "zamboni", "rink",
        "icerink", "stanleycup", "penguins", "bruins", "blackhawks", "redwings", "rangers", "predators",
        "preds", "capitals", "lightning", "oilers", "flames", "canucks", "leafs", "mapleleafs", "flyers",
        "sabres", "devils", "islanders", "hurricanes", "bluejackets", "avalanche", "goldenknights",
        "kraken", "thrashers", "bulls", "birminghambulls", "bhmbulls", "bhm", "bhmhockey", "birmingham",
        "alabama", "bama", "rolltide", "rolltideroll", "crimsontide", "auburn", "wareagle", "uab",
        "blazers", "pelham", "hoover", "vestavia", "homewood"
    };
}
