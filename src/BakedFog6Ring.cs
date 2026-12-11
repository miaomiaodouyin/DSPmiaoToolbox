// 4.2.51: fog6-only small-tower ring composed OFFLINE from user 2026-12-10 blueprint
// 只刷黑雾6材料+黑棒+地基\1s.txt (45 blds: 1x3009 + 2x2201 + 2x2103 + 8x2013 + 32x2002):
// 4 modules x 90deg @ R=60 grids (laser-turret outer ring); modules 1&3 rotated +90deg
// about their own 3009 anchor (yaw/yaw2/x2y2 rotated, tilt/pitch kept); 1x 2401 beacon at (66,66).
using System;

namespace DSPBlueprintOffset
{
    internal static class BakedFog6Ring
    {
        internal const float AnchorX = 66f;
        internal const float AnchorY = 66f;

        internal static readonly string BpString =
            "H4sIAAAAAAAA/+2dC3BU1RnHzyaBLI/EIFlkEQq+UbEGswSsl+TmXh8gbZCnlSqWR5BgLFEQoRQRJBsVKQKCIFGiYlR8ll1CpnRqnKHTanHq1E" +
            "FhrA3TmTpOp7WARDCv2/nOud/u3czeQzrTjpr5/2bimLD//zn57t1dZvbMjwwhRLYQIlMoznG/JwLCEeIP8n/XiXVinxDiacdx6Pt3+v0uIIRo" +
            "t4RYZwVqw41C1NiOixsXQvxM/rePODsz89XXlHwhpuYLMS1fiOn5QszIF6JfthB3Z6k/6ymPM3MyBU2w6xfxr4H/3df/C7rYtKcdwVFCdDonrK" +
            "+cDZqLnQxlcKjDOWEddx6wArUrzhqiO3BscDR9225lic1WoCnc4BMK0oh5XHmXJf9gis/Pp/r8fLrPzwEA/tAzPNDl+4wu32d2+R7876C3DzG8" +
            "b6sYWpYrr8O0bHk95rtfjPcaAQAAAAAAAAAAAAAAAAAAAPBthg4NZPGhgU6nzeonKq3AuA/3+x0amObzYf8Mn5/TeY10P6czHDg0AHo66T7E7/" +
            "ohf9fHg28vODQAAAAAAAAAAAAAAAAAAAAAeuKhgV5CiE+zrxTi+K1nrN8/VW2VzzSNOdlx6+OazcVNr8Zsx2mxOpxqK/BEeKwQcevQtrz9n+49" +
            "MH6UW+L0Up+RzcwPJD4so+Le3uJrF661yqOmUXcmZs3+JGZTcafTYmWKtVagasF+Kl526ub9t79+YPwlXKykEGJal+JsLi6paLX+8FCNVV5/jf" +
            "GPYMSm4oo3Y7YQrVZAPGYF5heNqxwcsR94vbZowZsx+3tc3Fv1TelSHPQWj1v9kCxe3xazKx/ZXLzILe50VlqB+b3HHfoyZl+9u0gWn8/FGapv" +
            "RpfiPoli0W5toh0PyjeGBiP2749GimjHdGBD7bj3OCEi9n1V7zY8fiBmD+Zi9dmkmNqluK+3eDHt+LOBxsm2mG03fxRRo2h3d1w0jkK/HnXf/g" +
            "0HYnaIi92+1b1Si/txsflUhzXTnXFZdsQeUbO5WBV3Wu3Oo/KuODghYu9wJozdtjtmn8vFQdU3vcuO+3uL97gzntUekxdPzbhT7bgp3LDrk5g9" +
            "+szBhh27Y/Y5XOx+JLuqy45zhBB/zr5YiM9EpzX00FKr/KN8QyycWEwPoJMxdAAmM/F5boZYRXe+pyCXC2oyOq175iy3Cs9vNI6eoR0JkeMWBL" +
            "p8IEzBczjo3XrzERXM1QTzvFs+uWODVd47ZNS/XyiDmW6wn2fLJOjwFgzwbnnin9ZbhVsajbLciCzI06x8rnfLfBlLy1RwgCY4MBlst05uXWq9" +
            "+9q713V2qt+Vp5w8EZQhVneZcr63YHRouVU4qc5odlTBQM3KIW8weUvnGfSTfE1wkDfYf98GueWsjEjKlPt6tkx6FG/Bed6ChS3rrcLCOmOuUA" +
            "WDNCsP5qD36X26Q13f8zTBMAcPiVY55fIFIWONkzrlXmmCQzj4kWh1p9to7P1aBcOaFc9P/o7Jl7hgiwoO0QSHcvCPolVOt7woZMRF6nT7eKZL" +
            "UhpvwTAu+Fi0qunOazS291cFQzUrf8+7ZX65zxmkgsM0weEcLNl32loUrJJPu729alKm2ztNcAQHd7W0WMP6VMnpFjdHZXC4ZsULkls9ZZ10Fs" +
            "u3vNb3dsvgCE3wQm+wbs8y+Tx13BvhAk3wIm/w+hmr3HdvxYWa4MXe4NfOGhn8YMpXpfSTizTBS5I3e4sKNoUb+ou4RQ+4WBO8lIPWvtPW4baN" +
            "8maf1RpNuYOCnjuIdEfegsu44LmWFmtl20arcGWjcWq4up6XalYe6f1dzzgb5ZafrZgqg5dpgpd7g/V7HpfBDPemH6kJXuENTp7xqKt1UsHLNc" +
            "ErU7daLYNLxoRk8ApNcBQHvX+N+3tnTF6WKzXBq5Jis3UWvfIp11UEYrMeKDb7PjvKpNRMZNr+FzsZuppDUmomQyvOGirgM8okNZO3lfsMgNgM" +
            "gG8XEJt9s+CMMgAAAAAAAAAAAAAAAAAAAOhp0KGB0XxogKRmGXRoQIrN0h8agNgMgO4DsVnPAocGAAAAAAAAAAAAAAAAAAAAQE88NHANm6ZIap" +
            "b3siPFZvWhSoPFZtKGIQI2GTEqQnVjWGx2mxDiKo3YrJCLSWomi6OmMbJTKayoWErNqLhqwf6qLy8Yw2KzqVzsIzaLcDFJzd7Z1iHdWIcHxKUx" +
            "jaRbZLkhYxOZbo4UxC0Wm03iYh+x2RguJqkZF69viybEZmT8UcUkNosmxGYTuNhHbFbExSQ1e8dpk2Kza/PiFovNaMfywIYUm8UtFpvdwMU+Yr" +
            "OxXExSM1ksxWbRhNhM7bjdtUDV2Cw2s7jYR2w2jotJata0sFWOYmdu3GKxGdmwpFHoifDYRzbFLRablXCxj9jsWi4mqRkXz2qPJsRmasetrtgs" +
            "mhCbGVzsIzb7ARtcSGo2xPlais2uCiu9zehuiM2u4wKSmq3o+NoVmynBzg80ChgjqfRJbr35iApepwmO5yBJzeSWe4eMSTuVdKagG2KzYi4gqZ" +
            "nc8pZGo3aokgmN16xcwkHvZVxbq4LFmqCZ2PLWpfLGUmKzaMqUdWKzUi4g7RYVKLGZKjA1K1upU1a39IiAur6lmqDNQdJu8ZaDWfGUKevEZtdz" +
            "AWm35JYL64yDrrLJ1qx8Awe9T+8v2tT1vV4TvNE75YjT4YrNUqecTmx2k3e6VzgdrthMBW/UrDghdbrqJS7YooI3aYITvdMdQ1stChkVgdTp6s" +
            "RmN3unezlteV6jURBWBRM1K0/yTpdf7oeMUsGbNcEfcpCkZnMuETY97eb3i6RMN53Y7EccJKlZQa+ATdNd+VslqvuhZsWyxPV0FltCZMi3vJat" +
            "i2XwR5rgZA6S1EwGpdhMXZYyTfAWDpLUjIP0BkAPmKwJTuEguck4OKx8mwzeoglO9Qbl23pTuGHQ5Cbp05yiCU7jIEnN7qTLsSBk7DulplrQDb" +
            "HZdC4gqdnVdFlWNhqfl6jrOU2z8gwOktRM/q5N4YbxHx6Xd9B0TXAmB0lqxsFM9xVhhiZ4KwdJasbBgBucqQn+OLnV6kTw0OFKGbxVE7yNg96/" +
            "xg2Ym3OAHvBjTXBWUmzWZJLcTLmu0v0ruRCbfdfFZj9hR9mlzuoSKTfzvdjJ0O0cinauLpFyMyk204fu4DPKdFuR3EyJzdL/48sQmwHwzQGx2T" +
            "cLzigDAAAAAAAAAAAAAAAAAACAngYdGpjNhwaOOG+bJDdTYrP0hwYgNgOg+0Bs1rPAoQEAAAAAAAAAAAAAAAAAAADQEw8N3MmmqTMPVpskNyOx" +
            "2ZzsuMVis786Jaa0Ykg1StxisVlUCDFLIzb7qbeY5GYkNqs7E5P+MSr+jVNiSrlZ1YL9VMxis9Vc7CM2m8PFx7fUmyQ3IzfWP4IR6cYi6VaHs8" +
            "sk2w2ZbioHR2wWmy3nYh+x2Vwu/veWepPkZkpsFkuIzQKiziTzjxKbxRJis/u52EdsNo+LT2c2mSQ3I7HZ0GDEZrHZX5233R2T2Cxis9jsPi72" +
            "EZvN5+KWzCaT5GZKbBZLiM0c5213xyQ2E4LFZou52EdsVs7FHUuOmiQ3o1GUZUdsFpsJccwkKxbdFQcnRGwWm1VysY/YbAEXty85apLcTInNlO" +
            "5ukVssdyzFZrGE2KyCi33EZnexweWO3GMmyc1IbCYWTiRNl5jdDbHZwoTYbOQxk+RmSmxGOxLiLo0CpoKD3q03H1HBhZrgIg7Ozj1mktyMDEv1" +
            "7yulzx3dEJvdzQX3jjxmktyMxGZluUrps0izcqV3y3wZS8tU8G5N8J5ksMkk7ZYSm6nfdXY3xGY/8xaQfkuJzVTBPZqVF3Mw9ZbOM1it4xes8q" +
            "5I+i3aclZGJGXKOrHZvd6VSb9FYrO5QhVUaVa+j4Pep/fpDnV979UEl3DwN/3r5JSV2Cx1yunEZks5eGdOnTtdEpup4BLNivcnLWHJl7hgiwou" +
            "1QSXcfCV/nVyuiQ2i4vU6erEZg9wweKcOjXdeY3G9v6qYJlm5eVJZVPy5T5nkAo+oAmu4OBfXlpmktyMnnZ7e9WkTDed2OznHPxnrNgkuRlNt7" +
            "hZacZWaFZcycHTjlNCcjN6y2t9b7cM/lwT/IU3SHIzJTZTl2WlJrjKGyS5mXr3VvxCE3zQG5SOsifCYz+Y8hWpA8UqTXA1BxucElMGm8IN/V1n" +
            "14Oa4EMcNF5eZpLcjG72Wa3RlDtIJzZbwwUXxotNkpuR2OzUcHU9H9KsvNb7u5LcjLb8bMVUGVyjCT7sDZLcjIIZ7k2/VhNc5w2S3ExpnVTwYU" +
            "2wOnWr1TK4ZExIBtdpgtHka1Dyr3F/71RyxWpNsCYpNltn0Uuncl2l+1dyITb7rovNHmFHGUnNckVBqf/FToYe5RBJzQbL0Iqzhh7jM8okNZO3" +
            "lfsMgNgMgG8XEJt9s+CMMgAAAAAAAAAAAAAAAAAAAOhp0KGB9XxogKRmI+nQgBSbpT80ALEZAN0HYrOeBQ4NAAAAAAAAAAAAAAAAAAAAgJ54aO" +
            "BxNk2R1Cy4ptUksVl9qNJgsRnZMPqIvFIyYlSE6saw2CwmhKjRiM02cDFJzWRx1DRGdiqFFRWT1GwAFVct2F/15QVjWGz2Ghf7iM1+ycUkNcur" +
            "PGqSG+vwgLg0ppF0iyw3meKYSaabIwVxi8VmL3Kxj9hsIxeT1GyAW7y+LZoQm5Hxx3GaTSU2iybEZs9zsY/Y7AkuJqlZn/a3TRKbXZsXt1hsRj" +
            "u+kA5sSLFZ3GKx2S4u9hGbbeJikpr1o2IpNosmxGbSUSSLyQJVY7PYrJaLfcRmm7mYpGaZj9fLUezMjVssNiMblhB1Jt0Vj2yKWyw228HFPmKz" +
            "LVxMUrMst3hWezQhNqMdy2IpNosmxGbbuNhHbPYkG1xIavbCiV0mic2uCiu9zfpuiM22JsRmc5ZbWz7eZSqxmRLsPKlRwGzjoHfrzUdUcKsm+B" +
            "QHSWr2PG25d8iYtFNJZx7rhthsOxeQ1GwjbXlLo1E7VMmEntKsvIOD3su4tlYFt2uCTye2vHWp9JIosVk0Zco6sdlOLiDtFhUosZkqeFqzcq13" +
            "ynxLjwio67tTE3yGg6Td4i0Hs+IpU9aJzZ7lAtJu0cokNjvoKpue0ay8K2kLSz69v2hT1/dZTbDOO+Xrv2w2ldgsdcrpxGbPeaf73MlmU4nNVL" +
            "BOs+Lz3unyS1ywRQWf0wRf8E73VtpqUcioCKROVyc22+2d7iba8rxGoyCsCl7QrPyid7r8cj9klAru1gTrOUhSsz4zM0rpaTe/XyRluunEZi9x" +
            "kKRmvablldJ0V/5WierqNSu+zMETJDUTI+RbXsvWxTL4kib4Cgel1IyCUmymLsvLmuAeDkqpmRukNwB6wCua4KsclG4yNzisfJsM7tEEX/MGB9" +
            "LbelO4YdDkJunTfFUTfJ2DJDU7MSOjlG72fafUVB/rhtjsDS4gqdmZqXmlJDb7vERdz9c1K7/JQSk1o9+1Kdww/sPj8g56QxN8i4NSauYGM91X" +
            "hDc1wV9xUErN3GDADb6lCe5NbrU6ETx0uFIGf6UJxpL6v+Rf4wbMzTlAD9irCcaFEHP6bM9wxWbrEmq8tIdJhRB/yxJim3tIznv4DQeoAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAPGdgD7zz+zbt6/8rD+LfvQfXGlRC9ZTAQA=";
    }
}
