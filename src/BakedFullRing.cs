// 4.2.56: whole-ring collector blueprint composed OFFLINE from user 2026-12-10 EIGHT new
// modules (配送器收集 1A.txt..8A.txt, incl. #2A/#3A/#6A/#7A internal 2002 mini-belt chains):
// 16 modules x 22.5deg @ R=60 grids, rigid translate (anchor = each module 3009),
// index + out/inn renumbered globally per module; 1x 2401 beacon at grid (66,66).
// Old 4.2.42 ring (1.txt..8.txt) fully replaced per user request m11384.
using System;

namespace DSPBlueprintOffset
{
    internal static class BakedFullRing
    {
        // local-grid offset of the composed beacon (= ring center)
        internal const float AnchorX = 66f;
        internal const float AnchorY = 66f;

        internal static readonly string BpString =
            "H4sIAAAAAAAA/+19d3hUxff+LNkQAgLSCUVQQyKgIKRqEtidi8EARmkBRDqErnQNLYlAAlIExYWEUFSqFIFN3QgSUESMERFEV4KGJiVUKUFD9v" +
            "ecuXN2Z1dd+PLx90cuc57nWnb3vHcy571zZ+a8M1OBEOLJL7DKhJAq/L91xEbIAfafs8lsclFHSKrNZoP/z6vypY4QUkoJmU11aT7ZNpuZ2rhx" +
            "d0LI6+yf3uTeNlCvXrc8CCnxIKSHnpAYPSED+OeuV3n/nSEN6vfvF9ilWv+36/+XQbChTCmVniZETyooOgj2Hp9M+PLvwXY4VUCnKuQ6LbPN4k" +
            "6BijsnD0JIWKWJOnLHZqM220J62XalffacdkHgwChZVf3xAH0CgTtA0Z6d7Kg2aQ+XAWn0SJoy221KyCIaTa62hy+BNI8IpBkokCZ7riTNw0wa" +
            "TyRNqe0a9SBz6TaBNFUF0tzykC2NNJU0FZE00OuBd1pNc3UjvtMqC6Sp4ylJI00ljZfY0uhIglNLU00gTYlsaaRx0lRC0ugIUQiZRAvKrrSfbD" +
            "hnBtJUF0gTIzvC0jhpvJE0JawjPImNnuBLIM2jAml6SNJI46SBbktwpUBi79Ok2T43YJ8GPq1WvXq1/+tMTh3Ph+sqL8GGKZSgSgGE3LXZ2FBZ" +
            "Ny42S7/hQDBOyrgGW1r5tFQ+9cGCDfMiOgj2Yp8Q+FIGW3vBrorBxvkM3dCKofClDLb2gl1NDHapLZ7Nrd+JaSObcQ0GuzoG22az0du2iVSXFp" +
            "cNX8pgay/YjzqebHhnT2Lv7B435mfKYGsv2DUIIYVeLQn5fsddWhCfTIetbxte97pZ+Tb5vXYjPzUr818po91GLqB5KV0sy8MORfT/xawMP2NW" +
            "MDlfqZI6dB+g17HxPALXRODW0X/agWdtOsEAAHjcp3c4sGKxXTcr+uT32gEwy5YRQipWVIEHugDXQuC79UpolZQ5dFiMIXxjk2TFd9577fZsNi" +
            "uDd/5BXx2ZRPNSIiybricpWGI+8UA8PVXgWx7OwLURuEXtElpt9Nt0WJIhfHXTZGXAL2YFgM+m/0HHLkukeSmRlqHXkhTrXLXE/GEgHh4qcIkL" +
            "cB0EnpJxl5YkJLCquHIqgJVs1Kdm5YuOZbSo1Zs0L6WnpbhxoNKOA7NJNtUYcIxLVdRF4Lmd/rQD12gUqBxLeq8dAIdk36GXGLDBUvukekMAZh" +
            "MxhJAKFVTgHi7A9VBasbTwOvUu3sGkFYSk/0/Sil56QnrrCemjJ2SHnhCznpB0PSEZekIy9er3eGnhd+VFWlEfVRIfFJbSShDs+5BW+KBTWuE5" +
            "Wtnu5F5a0QAnBxcXltBKxbl0ke1K+51d6mWAgy/8ij+jveTkoDROmoZIGmiLkDRFNQaw7kgzgTS9JWmkcdI0crQ0xYw0oMcJ7xDMWho/gTR9JG" +
            "mkcdI0dpDmHK1UnOGUu/IXSLNDkkYaJ81j4usJOkKiHudJgTQvSdJI46RpgqRZUHiOehdvZX2a3V4fsj7NUwJpzJI00jhpmoqjJ+/iDez19MaE" +
            "fow0zQXSZErSSOOkeVx8PQFpQMRV1C2IkaaFQJoMSRppnDRPiKMnIA28nuBLIE1LgTTpAmmuRvHJRGkPJWmeRBEXzhmnCyKueg8o4npJ/3Bd5S" +
            "XYvpgjxJlcEHFtX6L2RWSOUDuWyidZWbBxBhaCDV/KYGsv2H6OJ1udOdUd2BLyYdwipvqXwdZWsP0dwVZnPKU8U7vBfkoMtmfxVtmMazjYzcUO" +
            "Ggzh4MlO6NcgSwZbe8FuIXbQWLDToqQ8U6PBbil20Fiwx8Vm7Z4dLIdeGgz206jwU5vxLJoYcDfHp9SsHJ1kjmiy+GgIfF7Ww0LHxz6T23xhXk" +
            "jFFY+EgMIPBuhGQoiXDSfl2DpeO/AzCHyIsSiL5qXoLP5LboY/ddOsTFUaZQK7VOAWuXOW1A4ddyM0GIBhfNDODXArBG4z/QaNHJNBh/3YNjzn" +
            "pFlZnqxqEgun3aC3L2bRoi6JljfrX3p+3Iu6sNTbZkUhhMA0kY0LSnvpnYFbIzA0clNGZ9BhZ2uFr7zcMuTJ9o0zQVAKn2NV1LRUDb244WIQlL" +
            "gZB/byUvF6u4gdn0XgknbXaAco8fq24afajWqH8szf21/jJZ5tOTAgLHfi0PfDym6bFQOWmCtV+7iUuA0Cv9HkCn012cyUqhFKsvJkkqpU7T7j" +
            "Av22ZzqTwIafcihV/TkwKlV3uJS4LQLvqHeFDuuznSlV13RIZgAAPO7tC/T0rE9pXkqUZXtRkhI0TxWUPsWBUalqdgEOQOAVs27QiWO3saoY9o" +
            "UqHIU6Xjj7Bv3j4mZalD/X0s4WoJBHHsmd0jghIgKrgicOMl2qIlAM3oox21jwYHLQa2EHe/BqztpEx59tlQufl1ydngklbsGBdRwvw6XEQQi8" +
            "KOSavcRpYYHKea5fbhVyjd5gJZ5vOUcCldIJi8KSmiREPI8l5rPW6S4lDkbg5ezJ20wTA87krLkVoKy7aVbO7q8ZDE8eK7FfS1biS9NWshJDzy" +
            "sMSvwvD0gIAuezJw+Ar+XM8Q5Uzs7+JIKMG5wBTx4DXv80A16//lQGAEPDH+oGGL477OWLI/fNTJI5smay4qLldJqkB8fnHI6XWYlgyF+JqI6A" +
            "Co66f3B83uF4Vb1j6A9Z71xKYo7PuXEMQ8cFbPpwM3uHvZ1ppvcqajg6Li28Zf8b99pUxzA3d4xwFPWGvajrotKZY7gbx3ZireqLs1jl9Ktx71" +
            "ptL9ZqZXAcF5v1s02tnHZu7mgQa7UKOO7xyexzWXVs78bR6HBUXxbwN07LuXetUrFWWVHTfLK7EbVyjG7uqIi1in/j1kjVkbpx7IAC827Wnyhc" +
            "/4XAfLiekHqehPh4ElLXk5D6noRM9SQkzpOQ6cK/tfK78iIwfwG14jHWk2qw70NgHolOr1oLVKcDW0LuJTDviInLTtYTtJv1pNM+N12FxOVwme" +
            "2WxknzIpJGbYtOOu3d100gTT25o5Y0TpooJE209fDfSNNdIE1dgTRSIvFwk6aTgzQFtKv1OK2mc5Cmh0AaH9nSSOOk6Sy+nrpaf6ItBIH5KwJp" +
            "XpZ9GmmcNF0cHeEC2t16xEnB11MgTX3Z0kjjpHnJefRUQFsJpIkRSDNdkkYaJ0208+ipgAnMkTS9BNLESdJI46R52Xn0VMBGTy8Wb2Q5zN4Caa" +
            "ZK0kjjpHkFBeY4Z3xaEJh3eECB+cv6h+sqL8HuiiqHaD6TK5WJ2rRUPsnKgo0zsOpcvwy2FoPd3fFkqzOn8snWbrB7OIJdQF+xHpdPtoaD3VMM" +
            "Nkw6SYG5doMd49xBK+AKDhlsLQa7l3MHTQZby8Hu7dxBK/ibXEcGWzvB7oNqVGjGu1tPMIF5g1KzMnG8OeJgeqcQ+LyzUsRkri3HVQh9edmK4N" +
            "gzZqUrD/+/6cBftQtzrYcZMAjMTxXcDG9+06xcq1glC9gVBcBnW+Y2ue4dei2aMoE5jA9GuwHui8CX37LSRa8eZ4pfEJjHcYH5u29ZaXt2w+mW" +
            "W5YkyyFzGyYwH0cI6SAIzIe7KH5fQ2Bo5D7vc5xplHfd6ZexvuDXDJASw+esxH4tc1OLfUK/93qNCXO7cWAUmNfzdNYo90PgzLBj9hJ3CFMF5g" +
            "C8MfwY7WA9QYvy51jyf+33XMnCyUxgPhZLzAXmdT2dS9wfgZ9udJR+PNnKdOAgMI9KVgXmNaYeonU6/ML2/xUF5j04MArMfVxKPACBR9c+Sjd3" +
            "PPY3gXmr+EO0zYQf7QJzD75jcU8OjALz+i7AAxG4d4KVWvoedRKYQ/D6JlppO+thWtTlHcuqsgCl+t6g3DuNEyJGYVXwOeDpLlUxSAze6VeP2g" +
            "XmEzw/DsLg9R1/yC4wj3x5JQteLw6MAvM4lxIPRuAugcfsJV4RFqhEc7r9FnBMLXH+fEuqLlDZUfpx2IUnEiKGY4m55meqS4mHIHAM60Adpnkp" +
            "lS0fcYH5jvx3M+HJYyX2U0u8P+Y8W88APa8RbnTgQxH4HethCk9ZXoqXZbZ3oPJa3CcRg1YeC4bP1KpQlevTTzVgTx40/MPcAA9DtS8AwAUvht" +
            "H3ITCPdTgeoa9wxytcCj3MjUx4uMPxR/WO42KzPuIC81g3jiMcjifsjrr7EJiPRMdu1uN2xwAuhR7h5o6jHHe02v/Gqp1Ux5FuHEeLtdrVeoLd" +
            "cct9CMzHiLUKLSzIvb24bH+0mzuOFWuVOY6LzerGBeZj3Di+LtYqOpZm37tW3xBrlf2NaVHZuVy2/7qbO44Ta1V19Mn+jAvM33DjOB4F5rATDS" +
            "wu+S8E5oP0hAzWE+LtRUhlL0KqeBEyzVP93PXSwu/Ki8B8AmrFvYtzqQmCvccn889WK+xLIv/JaSI6PVq8QWCIe4H5JExcehVnUFNhqdMWsdOF" +
            "xOVgKcaSxkkz2UGarYw0bAfzTQvYUUkzBNJ4e0nSSFNJMwVJA0u8UwtvOWmFZwqkqSJJI42T5k0kTTXe63lM0ApPE0izU76epHHSvCW2NMsLLz" +
            "tpheMF0kyTYixpnDRxSBrYNWxZ4TnWET5VayHrcicIpBkkWxppnDRTkTSw+5iJk+b3Kk1ZRzhRIE1l2aeRxkkzDWWfOJMj7is8/gFlnzv1D9dV" +
            "XoI9HXOPFfn8CsxpDmzzZ6DMPWrLUvnUBws2zIssg2DLRLNmgz0Tg62OMm4xJeCjX8hThbUY7Hgx2KbCyyxRdKX3HRlsDQY7AYMNQ8EPCs9J2a" +
            "eGg52IwcYhHKj3Wz9+nA3hZLC1Fey3UUlS+10zpf1u0WFT2oavvmVWlnLty9RO6fSryL+YDMgaOdd+ODx048cLh8MPdtm1cRYCl7243Q6cXM3E" +
            "AAB4ycJP6dcMONIy87ZZucIPh5/BgfFweG8vZ+DZCHzAbxu9OfkG23KzVZ1k5Q7fcvOtdzfR7yJvMkVU0G2HImomB0ZFVBUX4DkI/JLvNnqr4z" +
            "UGXLuuQxHls2QTPTPpKquK0ptJigffcjOeA6MiapqLvigJgScuMdMx/a8wfdGTlxxbbn7ZIZ1emHSBVcWa2oHKOi61SuDAmJMf5FLHyQi8OnK7" +
            "HbiwZqBSmQfvxfc/5cCKZdBFx+HwiRwYD4ev7FIVc1FaQchsSgh22/83aUW8p3rN8CRkpichffXqhZ+7XuX9d+VFWjEPVRIltom0IgQ79IesGo" +
            "VZGe5UEu+gk3JqAbUpf/2tR/BPTvNxchBopSMeirh33xJhcrCvnFGWxkmzwEGaSVRHiCJmyd8TSDNT5q6kcdIsFFsaeIGJO2otFkgTLVsaaZw0" +
            "i8SWxouUsH1u9o4JYi/C9wXSzJAtjTROmnfFlqYCuc521Er+siObB1sqkCZekkYaJ81iTHji66lUSHjOfcCEZ7T+4brKS7CX4HwajnrkBgnatF" +
            "Q+IOHBVkcrMtjaDfb7YrChwwgzJ+erW2QOTIPBXio249DRkzkw7Qb7A5xZh2CPjbfRYVNqh+8OMgU/03ElW2sMn08PrKDAQvE3t9UPvVRHYUdD" +
            "wct+rrBQvK/LlL0JgXURCXTgirt02FlDeKMOycpxvp47W3mTHhxZxrIXv5x0ZC/e48CYvZjpkmRYhsBNgxLoiLF/MuBZLziyF49Hv0kvLLvDsh" +
            "cvFSUp13iS4X0OjNmLGS7Ay8WqeC+hhFUF9FUvVukYjFVRddkf9sOslvQ7wNYaL+XAuOw63gU4BZMMl/2f/s/Wb47Qq9dIPSGj9IQM0RMyVE9I" +
            "rJ6Q/vw78SrvvysvSYZUzBd8529Qg30f+YIV6PSjf33VaWhw6L2c0nBAftY/lEnOQIF8LL4teymvEwbkI+TUnzROmpVIGmiLgDSwQKbQ77EQIM" +
            "16gTQjJWmkcdKsQtKc8G/KSCNmpjYIpBklSSONk2a1o6WpTz9wWfS7USDNEEkaaZw0a8TXEztHV0hnrhVI002SRhonzYdiSwMKbTiBISbmSBCQ" +
            "ZpNAmqGSNNI4aT4SR09LC88x0vzx11qWA/9EIE1/SRppnDQfO7+ezjmdKrVZIE2sJI00Tpq1mAPHPk2+kANPecAceDf9w3WVl2Cvw+QJvFZSYR" +
            "3oYp+Qy2s6y0yZxiyVz5exYONkmsyUaTfYGzDYOAmmG1rRaY5eBls7wd7oaMZhSHmL6trOD/X7RpHNuAaDvcnRjNenKbDCe7FPyJNJ7e3rgmSw" +
            "tRPsT8QOGgzh5Dtbu8HeLHbQMNjnVn8om3ENBnsL6nfe8A+lKYUlNDHgTE7DUrMS5meOWNmpMBie+IWRf7GzAlZ9WSm0QkgXpt+BMdtnbk7p2G" +
            "o/pYP1/AD4h5zR526G+940Kw07x2VAj5ABr2+eu2Flk9AtpTeYRgq6jDlugLchcNTI1vQwLB1f3za890mz8h1f1jxmeGs6q7CE5qUMtdSxmZWA" +
            "K1PZ8R+7QS8iHP8xwuX4j08dJX6a6gD4bK3wagV5QUMXBzApE3y+AEoc+0zurquPhf6yMzIQSryeA6Oqa6SLqms7As8/+5S9xG9HjLUf/5Hy+1" +
            "O8xKMsEV8dDetRp+R5222zkosl5ovdR7mUeAcCX/3Ql954S13sDnIx/VxVLrZqdEParyMsdg90kott5MAoFxviUuKdCPzMe77U1ukaO/5DlIs9" +
            "OqUhnToZFrsrTC62msvFNnFglIsNdQE2I/Cwt1pTMkBdk75qn2Ox+/y41vTtwmKalxJnuVEaoIz2fSs36pmEiGysCj4t2N+lKtLF4PnDYnd+/M" +
            "euZv6ZGLzVky7YdWhbsr9ldNvMgVGHFutS4gwEjvcPpabCYpoYcDtnza0AZfNNszIjskIWPCCrADj2GQb87k9j2QMC78xMN4dpZOLJBmc5MMiD" +
            "62fc+yyFLHS87B9Il4Jjmk+2Bz+hAlD/7UiEbMcdn1XvuMcn8wA/oSLLjWMOOsIzu7ywhL0Rjt7HCRUWxx197Y6P8BMqctzcMdfh+BRrlsCxGT" +
            "+hwuLG8TOxVvGO4+/jhIpdYq0yx9AfsibzEyo+c3PH3WKtvg+Oi31C/nhBrdVdbhw/R4VjtukzI5xO818oHHP0hFj0hHTXE9JTT0jX2uoVw69u" +
            "/NLK78qLwnEPihXnmU4boyHYLlvd/ZNTHjotMy01vsQYEpV9L6e9mG7ZZDpifMl60mk352+EdEuOTLdI46TZh6SBtghIIx5rki+QxiJJI42T5g" +
            "skTZZpqRHOdhZJ861Amu6SNNI4ab50bml+chKrHRRI01WSRhonzX6xpXnZekQ9QOl2CyZWKxBI01OSRhonzVfOHeECRhrPlb6MNN+JstjakjTS" +
            "VNIcEF9PXawFbJcf+BJIc0ggTYwkjTROmq+RNMtMa+0tDZLme7FPI0kjjZPmICoc1ZbmJ6djTT5/QIVjV/3DdZWXYH+DOVWclJMJdG1aKp8vY8" +
            "HGyTQZbO0G+1sMNgxNO1uPS4WjhoNdIAY72npEPtkaDvZ3zu/sAhlsDQf7kPjOhnG/moyXwdZisL/HYON4XT7Z2g32YRRwHfzgiDHaeoImBlzL" +
            "aVBqVur7miPahEWFQPPeQSliyrCsqCahud5fBYGAC8ZsJ90IEX9A4Nd99hkXv3rcLkQcyYWIk+rsMxqtJ2heyljLujKzcndgdyZEPE0I+VwQIu" +
            "a4aNmOIDC0RZ/3Oc60bPu3D8g8e6Y9EyLC51jiNwb4hC7o9xETIuZzYBQiWly0bEcROP+drcadk612veBvfHs5/8dWGOt0+IXmpTzvpBf8lgOj" +
            "XrC7C/CPCBwyeqvR0vEYAxb1gn+1XWFsPeFH+/ZyJ7hesIADo16wpwvwMQReF7LPuLvvUVbHK7leEOq45vP7jCHWwzQvJd7SujRA0TXokHvJNy" +
            "GiCOuYT7J1q+1cxz+JdXz61aN2veD+wF1sCz/4vPf4Q3S8Xysm62vfbC6T9R3iwKgXjKntXOKf7XS7mWEv8eDwQGUDZ8WeaxnGUFbiKZbLHoHK" +
            "tbK9YcObJkScwBLzU3e6upTYisBWxuPDNDHgIhMifnLTrAyLbsd43BNKzIWI3dLnZUCJoR/zqxsh4i8IvMG01tiVAf+ck+gdqJywfhLRfGL3EG" +
            "glWVVw6eTG108yYGhGj7sBPo7KOADoYj3MNE8v1ry3bLAQHTeatrASQft8yaaq/467kdSdcDimq46LfUL6XlIdC904/oqOUIl4x773Icb8DR2z" +
            "Tfn2Ow7hYsxf3dyxyFHUL1THA1tCqnAx5m9uHE+KRYX2DIpqug+F4ymxqOh4myscT7q542nnop5gcQzrqBb1lBvHM6hw7F+ruRFOb/4vFI49aq" +
            "tXT35159dovXrh91r5XXlROJ5FseKdZjsNFSHY96Fw/B0zJ+1qNTd6Fec6SYguiYl9mTmRxklzzp6j9QOmZbBN0s4MOR4ApLkskKaHJI00Tprz" +
            "SBp4F0HzVFHQnRULpHlFSoikcdJcEFsaOKQe9ruCL4E0V0SFq2xppHHSXHTu02xgapCyN7zYCclXBdKMli2NNE6aYlSD4OspTVCDnHlANcgr+o" +
            "frKi/BvoTzz/35qEfOP2vTUvmARM0s+e006IszmEAARysy2NoK9hUx2JWLt7LpwPO9F8m9MzQY7KsYbOzouc54yWBrJ9jXMEsC7+zJozNYwqhe" +
            "QIXgql8f2g4JI/i8rIeFZUn8Aj1Dyw5MZmlEeNmfEZJyPV0SRtcR+K8fKhsnJ5tZ7uxuh2TlK56Ueyc233CoZzpLyk0VknKXOTAm5Xq4AP+BwO" +
            "b3KxsT+mxnm3iMiHQk5erl5hsuzfqUbeJx/rckZTdPyl3hwJiU6+4CfEOsiuVjttlzZ60mXs+AqoDn4dFZm+wJI9u8/qwqrnJgzJ2Ndsn23cR8" +
            "ASF7DOw8zDSfbJvN/D/lCwbq1euWByElHoT00BMSoydkAP/c9Srvvysv+YJbmC8IJU2NOgj2feQLbqPTrgoJ7ctss7iTOkz6N6cSHJC/a7MZbL" +
            "aFLMmQPacdWwjG6oYPyAfIAbk0Tpo7SJoCW7yBkEVOU386gTQDBdJkz5WkeZhJ8yeSxrMsvr0HmUu3CaSpIJDmlodsaaSppPkLSQO9HniniTsi" +
            "sBcaJ00dT0kaaSppSsWWRkcSnFoaD6GlKZEtjTROmrtImqqEGOFUcljcPtlwzgyk0QukiZEdYWmcNGVIGi/WEZ7kJNHyFEjTQ5JGGieNDdOZ2K" +
            "cR05k3HzCdWcfz4brKS7DhSWfz4AdtNjZUhnSmfsMBJniQ8+DasVQ+9cGCDfMiOgj2Yp8Q+FIGW3vBroDBxvkMubhdu8H2EINdaotnc+t3YtrI" +
            "ZlyDwdZjsK/bbIbbtolUlxYn1ztrNNieGOyZ7J09ib2ze9yYL1UpGgx2RR3Pzldu/IuhID6ZLUCte92sfJv8XjvIzm+rdMbQbeQCmpfSxbI87F" +
            "AE6gmgGw9Ds0p8WfIAl+y8FwLfPrnWDjxr0wkGAMD626mG7gxYsdiumxV9sqon0HHgivwYk4EuwJUQ+Nv4REOVlDlMAbGxSbLiO09VQExaXtz+" +
            "1ZFJNC8lwrLpukMBUYEDowLiloczsDcCr6WJhmqj32YKiNVNk5UBXAEx9blL7ccuS6R5KZGWodeSFCtXQHhwYFRAlLgAV0bg2F6/GEoSElhVXD" +
            "nlWJZsmH7aUNTqTZqX0tNS3DhQaceB9RwYc/IxLlVRBYGTN661A9doFKgcS1JXD4+ftcJwiQEbLLVPqjcEYE8OXIGvHu7hAvyITliKyQ64+Q+W" +
            "YvbSE9JbT0gfPSE79ISY9YSk6wnJ0BOSqVe/x0sLvysv0oqqOq6SGFgrzlgMwb4PaUU1dArx32m4ZndyL62oruOTg+1r9TEW+xvYWoedXeqxUw" +
            "B9hMnBXnJyUBonzaNIGmiLkDRFNQaw7kgDgTS9JWmkcdLUQNLE+V03AGlAjxPeIZi1NA0F0vSRpJHGSVMTSfOW305DsX+gU+6qkUCaHZI00jhp" +
            "aomvJ+gIiXqc+gJpXpKkkcZJUxtJE+q303DJ35f1aXZ7qYfmNhZIY5akkcZJU0ccPcE56vB6emNCP0aaxwTSZErSSOOkqSu+noA0IOIq6hbESN" +
            "NEIE2GJI00Tpp64ugJSCOeUNJUIE26QJqrUXwyUdpDSRro69r3pIA5Y/GEEphQfhAR10v6h+sqL8H2wRwhzuSCiGv7ErUvInOE2rFUPslq34AE" +
            "gw1fymBrL9gNMdg4cwo7zX4Yt4ip/mWwtRXsRhhsnPGU8kztBruxGOyz/r6yGddwsB8TO2gwhIMnO6FfgywZbO0Fu4nYQWPBTouS8kyNBrup2E" +
            "FjwR4Xm7V7drAcemkw2I+jwk9txkNpYsDdHJ9Ss3J0kjmiyeKjIfD5z3fC2TEezRfmhVRc8UgIKPxggB6s+/fjaJ5A4EktgEWhNC9FZ/FfcjP8" +
            "qZtmZarSKBPYpQK3yJ2zpHbouBuh7EQTGB8EuAF+EoGNlYKNI54KoMN+bBuec9KsLOcnmqzzDDZ+4x9Ki7okWt6sf+n5cS/q2Dk3oTpCYJoIz7" +
            "np5XLOjS8CQyN3wC+A7SO18nLLkCfbN87ELbWwKmpaqoZe3HCR7SPVgAPjllq9XcSOzRB46mONjMOgxOvbhp9qN6odyjOvNmvESzzbcmBAWO7E" +
            "oe+Hld02K0FYYq5U7eNSYj8EbvNEFePi/q2ZUjVCSVaeTFKVquufyDdM+etZJoENP+VQqjbiwKhU3eFSYn8EfuF0ZeO6Cs2ZUnVNB8deXVMm5R" +
            "vW9fJnB+hsL0pSguapgtLGHBiVqmYX4KcQeLESbNzbohmrimFfqMJRqGO/zsHGPP+mtCh/rqWdLUAhjzySO6VxQkRbrAqeOMh0qYrmYvBqNG9m" +
            "3wTMa2EHe/B0MQ3p+LPqATolV6dnQombcGDcBCzDpcQtELjlqYb2EqeFBSrnuX659W8NjV+wEs+3nCOBSumERWFJTRIiWmOJ+ax1ukuJWyJwPH" +
            "vymtLEgDPsAJ11N83K2f01g+HJYyX2a8lKfGnaSlZi6Hk9CyX+lwfkaQQOZE8eAF/LmeMdqJyd/UkEGTc4A548Bsz3Q1u//hQ7QAca/mfcAMN3" +
            "7OAVdeTelEkyR97HATqt0DGiljf7U2HIX4mojoDKNjH6B8fWDkcfI7tj6A9Z7/ADdFq5cXwWHZuw6cOm7B32dua9T6Vpg479a0Wpjnt8MvfyU2" +
            "medXPHtujYrtZz9qKui1JPpWnjxjFArNXT/qGscvrVuHetBoq1ehUcx8Vm/cyPJQpwc8cgsVb/AMc9Ppl9LquOgW4cg9ERXxbwN07LuXethoi1" +
            "yoqa5pPdjR9LFOzmjqFireLfuDVSdQxx4/gcCszh4Cy4/guB+XA9IfU8CfHxJKSuJyH1PQmZ6klInCch04V/a+V35UVg/jxqxb82nVaDfR8C8z" +
            "B0OmZaqjod2BJyL4F5OCYuU0xHjDmm00Zxn5tIIXE5XGa7pXHSRCBpgGVAGnHvvo4CaerJHbWkcdK0Q9JsNK39G2leFEhTVyCNlEg83KRpj6TZ" +
            "YFpqTDflG+EoMiRNlEAaH9nSSOOkMYivJ7PpM2MLQWD+gkCal2WfRhonjRFJs8y01PiZaYtRVPB1EkhTX7Y00jhpqDh6yjItNbYSSNNZIM10SR" +
            "ppnDSK+HoC0oDAHEnTRSBNnCSNNE6aDuLoCUgDo6cXizeyHOZLAmmmStJI46R5AQXmOGd8WhCYP/eAAvOX9Q/XVV6CHYkqh018JlcqE7VpqXyS" +
            "VT0Hj8/AqnP9MthaDPaLGGycOZVPtnaDHYXBhhnPT0358snWcLA7icGGSScpMNdusDuLHTQYwqkKDhlsLQa7i9hBk8HWdrBfEjtoLNjyoGLNBj" +
            "sa1ajQjH9mOmIEgXmDUrMycbw54mB6pxD4PO35E0aQubYcVyH05WUrgmPPmBUYoA9xowN/GYHXL1vLgEFgfqrgZnjzm2blWsUqWcCu9wD4bMvc" +
            "Jte9Q69FUyYwh/HBQDfAryBwixr7jOuXHTSC4hcE5nFcYL6l+j7jWHbD6ZZbliTLIXMbJjAfpiPkOUFgPtxF8dsVgaGRG7P0oBE0yrvu9MtYX/" +
            "ArO6gYPmcl9muZm1rsE/q912tMmNuRA6PAvJ6ns0a5GwJHNsq0l7hDmCowB+AaTTONiaYjxqL8OZb8X/s9V7JwMhOYD8YSc4F5XU/nEndH4CdW" +
            "bTXe9dhnBB04CMyj+GHQ5jorjHsj9hth/19RYB7FgVFg7uNS4h4I3Ch+q7FRl0yjq8Dcv8UKY9CtnUYUmHvwHYs7cWAUmNd3Ae6JwN+32meMSd" +
            "tmFAXmELzjbfcZR5rWGou6vGNZVRagVN8blHuncULEAKwKPgc83aUqYsTglS3fxoIHk4MTPD8OwuCduJ5qRIF55MsrWfC6cGAUmMe5lLgXAq8q" +
            "y7CXeEVYoBLN6XatNEMtcf58S6ouUNlR+nHYhScSIl7DEnPNz1SXEvdG4AOmI8Zs01pjXkply0dcYL4j/91MePJYif3UEu+POc/WM0DPq58bHX" +
            "gfBDYtW2vcxIC9LLO9A5XX4j6JGLTyWDA8eWpVqMr16acasCcPGv5X3QC/impfAABgeDGMvg+BeV+H4xbjNu54hUuhX3UjE37N4Ziu3nFcbNZH" +
            "XGDe141jP3SESkRH3X0IzPujY7Yp3+4YwKXQ/dzccYCjqF/Y/8aqnVTH/m4cB4q1ajYdYXfcch8C80FirUILC3JvLy7bH+jmjoPFWmWO42Kzun" +
            "GB+SA3jkPEWkXH0ux71+pQsVbZ35gWlZ3LZftD3NxxmFirqqNP9mdcYD7UjWMsCsxhJxq2uOQ/EJgP0hMyWE+Itxchlb0IqeJFyDRP9XPXSwu/" +
            "Ky8C8+GoFb/ib6BjIdh7fDL/bLXCviTyn5xGoFOpf32BIe4F5iMxcXnBP5COrRVnFLeIHS8kLgdLMZY0TppRSJqL/r50VK04JsYq2rSAHZU0QS" +
            "CNt5ckjTSVNKORNLDEe26tKCet8ESBNFUkaaRx0oxB0pTwXs9jglZ4nECanfL1JI2TZqzY0sTV8nbSCk8SSDNNirGkcdK8jqSBXcN+9dtpgI7w" +
            "qVoLWZd7skCaQbKlkcZJ8waSBnYfO8pJ83uVpqwjPEUgTWXZp5HGSTMOZZ84kyPuKxz7gLLPnfqH6yovwR6Pucff/QPpiFpxbE5zYJs/A2XuUV" +
            "uWyqc+WLBhXmQSBFsmmjUb7IkYbBhlTK8VxZSAj34hTxXWYrAnicF+o5Y3SxRd6X1HBluDwZ6MwYahYL7fToOUfWo32FMw2DiEA/V+68ePsyGc" +
            "DLa2gv0mKkk8X29NDz76gnHYlLbhq2+ZlaVc+/L96Wfp7dfGMBmQNXKu/XB46MbD0AwPhx/ssmvjWwh8rOgpO3ByNRMDAGDbKH+q6wfAkZaZt8" +
            "3KFX44/AQOjIfDe3s5A8ch8OiVvnTIj0FG2HKzVZ1k5Q7fcvOb1xvSgH7hTBEVdNuhiJrIgVERVcUFeCoCv7ncl74e24gB167rUERVn9CQ/vZt" +
            "HVYVpTeTFA++5eYkDoyKqGku+qJpCLx3QmvauEFVpi968pJjy83hPz9La6R9Y4CqWFM7UFnHpVaTOTDm5Ae51PF0BG5Q+JQduLBmoFKZB2/0FH" +
            "8OrFgGXXQcDj+FA+Ph8JVdqmIGSisImU0J2WNQu+3/m7Qi3lO9ZngSMtOTkL569cLPXa/y/rvyIq2YiSqJEttEOhSCHfpDVo3CrAx3Kol4dFJO" +
            "LaDn26f/rUfwT04JODkItHqEPOu0d1+SMDnYV84oS+OkSXSQZhKtR4hTljxZIM1MmbuSxknzttjSwAtM3FFrjkCaaNnSSOOkmSW2NBNIggH2ud" +
            "k7Joi9COcKpJkhWxppnDSzxZZmMUloDztqJX/Zkc2DzRNIEy9JI42TZg4mPPH1VCokPGc8YMIzWv9wXeUl2Ek4n4ajHrlBgjYtlQ9IeLDV0YoM" +
            "tnaDPVcMNnQYYebkfHWLzIFpMNjzxGYcOnoyB6bdYL+DM+sQ7MO3bhuGTakdvjvIFPxMx5VsrTF8vrvjk2yh+Jvb6odeqqOwo6HgZT9DWCje12" +
            "XKfj4C6yISqC7zZ8Ows4bwRh2SleN8PXe28iZdk3bWANmLX046shfJHBizFzNdkgwLELhpUAJN+HE9A571giN78Xj0m3TDzBQDZC9eKkpSrvEk" +
            "w1wOjNmLGS7AC8WqaOA9l1UF9FUvVukYjFURve9MezzMakm/A2yt8TwOjMuu412AF2GSwbt4x3+2fnOEXr1G6gkZpSdkiJ6QoXpCYvWE9OffiV" +
            "d5/115STK8i/mCOxdz1WDfR75gMTrdvbhBdRoaHHovpyU4IPcszmKSM1AgH4tvy17KqcKAfISc+pPGSfMekgbaIiANLJAp9HssBEizQiDNSEka" +
            "aZw07yNpdMWbGWnEzFSaQJpRkjTSOGmWOlqaDXSQy6LflQJphkjSSOOk+UB8PUFHqKaQzkwRSNNNkkYaJ41JbGlAoQ0nMMTEHAkC0qwSSDNUkk" +
            "YaJ80ycfSU5bfTAKT546+1LAe+WiBNf0kaaZw0y8XXE5BGPFVqjUCaWEkaaZw0KZgDxz5NvpADX/SAOfBu+ofrKi/BTsXkCbxW5sI60MU+IZfX" +
            "dJaZMo1ZKp8vY8HGyTSZKdNusNMw2DgJphta0WmOXgZbO8Fe6WjGN9DRsMK77fxQv28U2YxrMNirHM34BjoLVngv9gl5Mqm9fV2QDLZ2gr1a7K" +
            "DBEE6+s7Ub7DViBw2DfW71h7IZ12CwP0T9ztcXs+icWn2MiQFnchqWmpUwP3PEyk6FwfDE+/Udw84KWPVlpdAKIV2YfgfGbDvcnNLxEQJ7F2+m" +
            "4xnwDzmjz90M971pVhp2jsuAHiEDXt88d8PKJqFbSm8wjRR0Gbe5Af4YgbMWmGl0nRfYsubeJ83Kd3xZ84H5Znq4Zh9jXspQSx2bWQm4MpUd/2" +
            "HWEbJIOP5jhMvxH2sdJd5Bv6r2AjtBolpBXtDQxQFMygSfN4ISxz6Tu+vqY6G/7IwMhBKv4MCo6hrpoupah8C9Om+3l/jtiLH24z9+7bydl3iU" +
            "JeKro2E96pQ8b7ttVrZjifli91EuJV6PwJWbb6P9L6uL3UEupp+rysWKFm6iawfBYvdAJ7nYSg6McrEhLiXegMDNH99Gd85sxI7/EOViDd7fRO" +
            "cdhsXuCpOLreZysVUcGOViQ12ANyJwh6Vmmv2YuiZ91T7HYveflprp+82uG/JS4iw3SgOU0b5v5UY9kxCxFauCTwv2d6mKTWLwbtaraj/+Y1cz" +
            "/0wM3vBl3xhQh7Yl+1tGtzUcGHVosS4l/sR+YMnFLPq933VDYsDtnDW3ApTNN83KjMgKWfCAdAfg2GcY8Ls/jWUPCLwzN7s5TGMznmwAAAAM8u" +
            "D6Gfc+S2ELOnoXZ9Bd4Jjmk+3BT6gA1H87EmGr445m9Y57fDIP8BMqtrhx3IaO8MxOq9WHDdmP3scJFZ867rjV7vgIP6Fim5s7bnc4fsqaJXBs" +
            "xk+o+NSN4w6xVvGO4+/jhIqdYq0yx9AfsibzEyp2uLmjWazV7uC42CfkjxfUWt3pxjEdFY7drD9ROJ3mv1A45ugJsegJ6a4npKeekK611SuGX9" +
            "34pZXflReFYwaKFSOtJ+kmCLbLVnf/5JSJTp2sBXQtY0hU9r2csjDdEm09QdeZTjvt5rxHSLfkyHSLNE6abCQNtEVAGvFYkzyBNBZJGmmcNDkO" +
            "0hRQONtZJM1egTTdJWmkcdJYxJYG3mmiWO1zgTRdJWmkcdLkii3NVtMW9QCl2y2YWG2fQJqekjTSOGk+EzvCH5uWMtJ4rvRlpPlClMXWlqSRpp" +
            "Jml/h6WmVaaoRdfuBLIM2XAmliJGmkcdLsRtJ0sh62tzRImv1in0aSRhonzeeocISWZrXpM6djTdIfUOHYVf9wXeUl2Hswp4qTcjKBrk1L5fNl" +
            "LNg4mSaDrd1g73UEu4CuMOVLhaOGg71PDPZG0xb5ZGs42F+I72zo1ctgazfYX4rvbBj3q8l4GWwtBns/BhvH6/LJ1m6wv0IBV13rCbrRdMSYGH" +
            "Atp0GpWanva45oExYVAs37zOdPGEEZlhXVJDTX+6sgEHDBmO2YGyHiAfvWZ9OsdPuyg3Yh4kguRNRNtdIJpiPGvJSxlnVlZuXuwO5MiPizjpB0" +
            "QYiY46Jl+xqBoS0as/Qg07Lt3z4g8+yZ9kyICJ9jid8Y4BO6oN9HTIiYx4FRiGhx0bIdtAsR6x2lofp9dr3gb3x7uVbTD9G9EfuNeSnPO+kF93" +
            "Jg1At2dwH+BoEnVD9Ke3fJZMCiXnBI4iHa8tZOdjgO6AVPcL3gPg6MesGeLsD5CLzwbSsdlbaN1fFKrheEOm4+y0o7m9Ya81LiLa1LAxRdgw65" +
            "l3wTIn7EOuaTbN1qO9fxt2Idly3fZtcL7g/cxbbwg8+/u55qHO/Xisn62jeby2R9X3Jg1AvG1HYucQEC12t7zF7iweGBygbOitptjtFXWImnWC" +
            "57BCrXyvaGDW+aEPEDlpifutPVpcTf2Y/zsZ6gm0xrjYkBF5kQ8ZObZmVYdDvG4y+hxFyI2C19XgaUGPoxR9wIEQ8hcLT1MDUz4J9zEr0DlRPW" +
            "TyKaT+weAq0kqwoundz4+kkGDM3o926Av0dlHACsNq1lmqcXa95bNngYHaOtR1iJoH2+ZFPVf9+7kdT94HD8UXVc7BPS95LqeNiN4xGH4wn7Hf" +
            "vehxjzKDp2sx6333EIF2MecXPHHx13tKqOB7aEVOFizKNuHI+JRYX2DIpqug+F409iUdHxNlc4HnNzx5/Fou4Exz0+mWEd1aL+5MbRigrHpYXX" +
            "KZze/F8oHHvUVq+e/OrOr9F69cLvtfK78qJw/AXFinMLz9HzEOz7UDgex8zJ4sLr9IK/gYoSopNiYl9mTqRx0hQiaZYWnqNwTjhsknZmyPEAIM" +
            "0pgTQ9JGmkcdKccJDmOmueKgq6syKBNK9ICZE0TppfxZYGDqmH/a7gSyDNaVHhKlsaaZw0v4l9mov+9SmoQcre8GInJJ8RSDNatjTSOGmKUA2C" +
            "r6c0QQ1ifUA1yCv6h+sqL8E+ifPPS/moR84/a9NS+YCEB/scPeMfSEEggKMVGWxtBfu0GOyr/r4UpgPP914k987QYLDPYLCxo+c64yWDrZ1gn8" +
            "UsCbyz9/sFUEgY1QuoEFz160PbIWEEn/98J5xClsQv0DO07MBklkaEl71VSMr1dEkY/Y7AG+tcoV/1b00hd3a3Q7LyFU/KLUm8QGf89SyFpNxU" +
            "ISl3igNjUq6HC/A5BF5d9Qo9XqE5hU08RkQ6knLWpAs0s5c/hU08zv+WpOzmSbnTHBiTct1dgM+LVfFI82asKqCv2mri9QyoCngeSns2ZFXB+r" +
            "Dz+rOqOMOBMXc22iXbd0FHyCDv5RX4waezWev5L1PIlboTQk7qCTERQjwIsQOByZGUNGnSpEmTJk2aNGnSpEmTJk2aNGnSpEmTJk2aNGnSpEmT" +
            "RsqFQc7fo3LlyizXz8Sf/w/hLkiiFGQCAA==";
    }
}
