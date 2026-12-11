// 8 collector-module blueprints (user dir 配送器收集 1-8.txt), parsed at runtime via game BlueprintData.Import.
// 4.2.37: bp1/bp4 replaced with user 2026-12-10 beltless redesign (23 blds each, 0 belts, 6 claws).
// 4.2.9 NO-ROTATION scheme: anchor = first 3009 analyzer; module k (k=0..15, bp=k%8) is translated rigidly
// (yaw/pitch/tilt kept as authored) so the analyzer lands on the k*22.5deg phase line at radius RingTowerR+vLen.
// User prescription (m22810): belts must stay exactly as authored - no rotation.
using System;

namespace DSPBlueprintOffset
{
    internal static class BakedCollectorRing
    {
        // 4.2.29: 54→60 cells — user asked outer ring 6 cells farther out again (in-game check of 4.2.28).
        // At 60: laser-outer to module-innermost margin 9.09m, cross-module gaps 13-16m, all-latitude 0 collisions.
        internal const float RingTowerR = 60f;

        internal static readonly string[] BpStrings = new string[8]
        {
                        "H4sIAAAAAAAACu1ZTWgTQRR+m2zS1dak/1Ko1oMg/uBf01pom0y64EFFPdQUPTQ9tIoeilaqiIKCNanooQSkJhQiCNoqqBBoY3poC1Z6UaQ9VB" +
            "R/qAgerK1FShXtOm92Nokp+HPw0HQ+eNnJzsy3w7xvZ+a9NQGAhRtiObVMXpZAAxjhtzNhJb2GNE3D/0OZwxKMaGEyTU3qKopqWqRG44A4mtnv" +
            "MvgzGmTdZs0Ac9RqadlDzSsn6pJtsbcjXTi/Cw0xmfdv9r+AzsYxBZVNAMWQ7ZbhBpEGi3qxcqGzE51MRqfz/c0Vo6gQ1smh/q4TnSyoVE5KUK" +
            "e9obIqcX/SplzRS84y7MAkuUJv7JUvAD4Bh7a1NTFtAksLKBr6Jumiqddc5BsVzV6YdmEliiYLC1w0DXJCNNF2IZqlChQN7nVMNHR5iq6Gt+Re" +
            "kmiYXrhoZs1ipRHQRWMFLho89aDlRuxuY0/DU5MhmgKLEI2ALpoMSFppftAtKnmlsWGBi2ZOrDQCoItGAS6aCXoQvrOupO/p/JSrlXyIoGjs2I" +
            "qLxiML0QjoosEYm4mmc97FRIPRE1aiaLKxwEVTKwvRCOiiwWNLueKA+JmmSxsgxpkGG9nsdpve/O8zOQWWpWWLASGeQilTSgECdFvBUFk6frhP" +
            "vj1SbiRlUp0tsDgR4qkP5mzMi2jo7I6iHVgpnJ1eCPGUBXO2kc+QGq0VWCmcnV4I8agx7uwgfbsxt/7Vs00s42mGEI/2mLNjdM8OZ5VGpa4zUa" +
            "wUzk4vhHiUxpxt0zCEC/finl375UqvcHZ6AZ2dQ6+vMjYCjBb3k5Hv46Tp1vaqwpmI+sQfcB69H1FPKcPEvyvPPRTcE7te+ay6/mVEPfI+ohof" +
            "5xVFD929ssTieYM41yAemGiLE1/sec0IkLhzspVcZcRqTKMPlOkDkTiLk1itOnFDCnGeQbxBqyGhjoekyUOqukv86trLAefg3Yi6fstBV/u1x2" +
            "QoWB3rmfGpxoh54gEsFp141vwrcb5B/Lythow98JEmH6kKr/GrXkqAxI4Th1xnJ1so8c5Y42ef+qJdHzF/GcBs1onnUogLDOLNdf1kbPV+NhVT" +
            "70rZyI7RqVDOPSLjfbtdQ8EDsY+rHKqTE9sTvmLEnpSpKDSI93W3xYlzih3quC/gROIW62lyM4bEJJY/URqfimxOYjLpxLVJxOwGfs+En5N39x" +
            "aUIQAA" // bp1
           ,
            "H4sIAAAAAAAACu1aa0wcVRS+AwO7La8CtYVapC3vlzHlscRd2EuH2BJbbYgK/MAaU2poogXqI7VNBQOLj5QUjImsVOkPMKk2Fodd" +
            "2CVpi7HYRNP4CD5iiCItsTYgJrY1bWW85z6G7dYu+sMfXeYkh9mde883Z8757uuwIQihMK4gEVxBJKQh1MtvR6A8cnVqmgbfRyPO" +
            "SEhGvTiBqNSTOIzQ4CaNC9LlGfp3GVpcqmSEqonWEB0gqhIdJOoi6pZZu9Bg6Id7IL63KshM/H/T/0sg2eBTtzkXkWSvK4OES6cT" +
            "3dB4a7IXjEKE0UTfweJc3ahACWQUSq5W814JjWkahqd1aL/ZP9q62gUGUdArinWukpsRPAFcu++5hbAZsrQESENGEiMNUFOQZjJ2" +
            "hxtIEw29OGmqZYM0hjDSwFpHSWPSNDuQ5iE0Z7eVF9GZJgZ6cdLUyAZpDGGkCUecNBN980PL0U94lsw00AikWQEfOGkGZIM0hjDS" +
            "mJDP8gQboTg1pkxshCKhFyfNNtkgjSGMNGakzzQHh9MQxrCnOWk6Svc0sdCLk0aVDdIYwkgDZ2z99HQsI9kCy9OeplpKmjjoxUnj" +
            "lg3SGMJIsxz5LE9AmnPz5PRUWUhJQwsLnDQu2SCNIYw0UB3UT09Amg6fjfBK+MBJMygvkGauIsQgzRIVJ9/rFpkLkF4zHtROYbER" +
            "hk7RMTHRrPu/rxlvk5eW3gni5MXaQnM+0iu5UsOuoROdbC9CC3N+yTbkzhQnL7LSZIsKLCQbGo1kB5c4eXGUJltUTqWzH1iO7utQ" +
            "jWQHlzh5UZMmW1Q8pcOJFmg0kh1c4uR1JT3ZxzU7Nqbx4BQnrwfpGzQ4wsHIbq5dM2QkO7jEyes4+gaNJrunYhgajWQHlzh5/UXf" +
            "oNFkk2n8ZGuRcfQKMoFk30WuE6YcNo1HIFTWkv+XJ/GGqow/q5YkHx63wH335viyxl15I1mHRi3hb0danrqgKnBAz0ZAElGUk/Tq" +
            "HACvEsD7TIgCj3ZL3ozOy7bMy6ryorLWDexiwNkjbZ0rixv+KC4CYDgfZAQAXi2AP7vowedDv8N132y0eX5Wlbfau0p3f6gqXec9" +
            "mExMeHJri/eFhJn7G7ZIVudVVcnlIJqZ4VXJNwMnCGCY5H698i2um463HZnNsaTYk9z1BBjui1DEeaOKL713qRA85oMBmUwMr5oA" +
            "h/gAJwrgklUO/AV43L/RNlW6u/TxH1QFPM5Kc3CPW71nd1hH9u58wzpPPM4SHocz4Bo/j9cI4EesW3C2y4PrHsO2EqVdSXF0lZ5+" +
            "X1Uaf3zY/mjPGB7tVry2KYcCDwSPV3CQsDCGN+Dn8d0CuE/ZjL8cd+A6B7b1lrdTAAC++nSlvfd6EwGu8J6YdCiFr3aVAnAsBwkN" +
            "ZcCqH/BaAVz/hBc35G2noaj7JJ8CQ4zf3OPF565p9snPX/GWavkKiowceT6puSRdhIL/48DtF4ok3+TtjNtOkwfFQdOhcj15B9oe" +
            "tDdO3zsC9/+cO+AGj8VvHyWO5/Lz+B4B/M67bbrHPdYC5SKhGwD3d7fhpOvg8eveXwjwjaYOqyO5uSRFeMyr1oN+HicLYNKxjMy2" +
            "uCX/gqf3Sr7SRwbI9FhcEYw86nF6DvV4Zv8R6jHsvFLB49sMkHUC+Fo4wgz4d0/bsgJluvVYCWp40gUjjwL351Lg/v4pFwDDxL8+" +
            "ADC0fWVKZQsDGdL0J5n1ce0Kfc2Fn2XeVKQHww3CsI0cCsAjOPKbETNcz42lfzBMEYbt2kuYPrH466HXZhzUcEMAw9QFQ40ZkjXs" +
            "Zbe6aTFX04RhGDmsinf8WGOGqQGemC4Mz2indFf7KgapYVoAwwzfqH5K3IXg1MYuHtVM36iSeZxWzb7XWHAyAjwxyzeqyWBI3rFm" +
            "lhlmBjDMFoZisYB33O9ZPKo5vlGlrvYkDlciFpzsAE/M9Y2qeMfjDzDDnNsY0i+01v03vzn/85ouAAA=" // bp2
           ,
            "H4sIAAAAAAAACu1aa0wUVxS+w+6yixQQqMDSUhF5L5q2y6vdxR0YI2IbMKbpLzXtDyTVpAGtaSCkpYksTU0fsWlaVlSigZjWtDUD" +
            "yzLYKo0ljSGkj1hNGkKQlsRGCzaR+sCd3nMfw7DWpf3RHy5zkssMd+b77tlzvntn7slEIYQsrIHFsgYmIBWhbtYdi9bho09VVfh/" +
            "OPZbAZ1Xj4lm1C0KXfYAQn1VKjOk2avkbwxa2hrMCKViJ+y4peCWhlsLbs24teqOkXKf2AXxvb+BXU/+b+3/Mkg2+NRpK0LIjDIr" +
            "SbLP2f1w8f5kL4CiOGi8J1hGQN+dKkOoWAoHMuGjy7ZPQNWqKsJon6NZDx8pDk7i6M0N5jYEI4BrT+5fCJthy8tANHi2UdHQtSiz" +
            "slYnmng4YaJJtRiiMYyKBp51RDQxQdUTKpoEOGGiSdGJZrYmyhDNMjUQTTRiohnveSMwp06I8cKCaFbCCRON3VhpDENUNFakezzN" +
            "4lYoJ1TyF6FH4C4mmjqzIRrDqGhsiImmfv7rQA4SxffUGW2lSYQTJpo0Y6UxDFHRwB5b2z1B53qdaJLghImm1RCNYYiKZgXSPZ6g" +
            "cyy4IBpSWGCiaTZEYxiiooHqoLZ7gk7YPW2+dtIPonkUOphoWgzRGIaoaOBdt9RWjLSa8a/qWZG/CMNN8QkJ8fT2f18zrjMvr/Yw" +
            "mI8Va0tsToQ6WCVX+MBeBhd5+Tc02YY9nOZjRVaSbF6BpbV+I9mRZj5WHCXJ5pVTY2ZHpvlYUZMkGyqeV9QJ0ZjZkWk+VlfSkg1F" +
            "J6Fx1wBcNJIdWeZj9SDtBQ066RccRrIjzXysjqO9oEGnkezINB+rv2gvaNAZ+rmOkezIMEj2KnwctzroMh6LUOVbznuD6fOytK9J" +
            "rrjQt6UM+i9UJ1c25TqGHI1R5XUfHy7d9ZsswQa9EDeryotygladA+IUTnwnGhHi4U5BmRq76S64KUs3omMHQF1+IJ52DK3+M6b8" +
            "Rm1VaQMmhv1BXhjiVE588OqgeMZ0Wazvfdo9eEWWmjsObdj9hSx9ODUoXg6q4nBnqzKneJXv5adcvr9kqYiRqDbK12BeTJzGiWGR" +
            "+3nuklg/nez+6vaO/t6xif5XMDH0+1kofNfs5T9Yt/eDx2wyIKuV8qVaBFK05MR2TnxvlVfzeKNr94adv8gSEBfkeMV8HOfJ0XZl" +
            "dGLHM7fe3e8KYo8LuMfRlDjFstjjdE588dnNYmr/oFjvFd0VUodUg0Nx7jNZem28zrOuawSHQlTcU14JBgSPVzISi4Xy2UM8fowT" +
            "91ZVix9d9BLi7o0dhACI7+zZ5pm9uxcT1yhfTnol09uHNgBxIiMxmShxWgjx45y48CVFvFW0lYSi/ryTEEPyXmhUxIy7qmfy+XeU" +
            "o0GnlPBNydDtjLaKXB4KVgNuDQlFhj557qStJHlQHNxrOVHCkzd+4DlP0/T6IejfVHeEJI9/+ygwvuYQj5/gxDuPtWseH3YVS7VM" +
            "bic/aacejx5UfEKxdHr+hOv3rLaKtdxj9s1PS4jHqzmxCU8OPEFwLFcox+ecUg+eIKdH3/fDzCMe51KPR168WgIew5tXNnj8gAmS" +
            "yYlb8MzDsvIMd1qVAzHF0vbmTytePnKpFGYeDYWDELdOpZOZBwv/mjDEcO1HazZ9MAAxPBj2JHVI5GcufJa5qEgPwCwOjFY94usM" +
            "OKN6CXANAwv/AFzLgVb1TfJTYEdx/DoFZoUBZnMgBJEDBb9ctZSrORw4gjerHOhEfQSYHWbEXA5sV89qvzFuCwXmhAHm6aM6g92F" +
            "EU8lLh3VfH1UYYUVyn8asCIKzAszYoE+qgSIR9z2B41qfhhgoT6qHDgfWDqqDn1UyW/sqgkMqRRYGGbEIn1UKdAeOLOJRtXxACD5" +
            "h9S6/wYeELDWmi4AAA==" // bp3
           ,
                        "H4sIAAAAAAAACu1ZW0gUURj+x911b7ZrrhoWZBHhQ2Fe1gtk7rEBRYKoEOspWsGiHkTKehGqF3cNS8ou4Cboi4UWBK5pbQ8pZAhBPUQEXsiKkg" +
            "izlzQXZTr/OWd2vUCXhx5czwf/zu6ZM98M5/tm5v//jQMAkwiEXQRCAQ1gWAzbYQPdBjRNw9+D9iEFjNBBxrR2orSlPQLo3asJQAQ17NMKf4bX" +
            "CFBFw2oGsNGw06g38fHlEQvzSBuu78pATLn+Lf4XUGy8plbLTqBibykJo9gDaX3hzNt9K8WOHhSnH3ThSU1h1CFu9XcHGeh2t+WMAh+0d2RBSy" +
            "/5pk17cCcewCy5jk+uMl4EPANeWtbZ6LJJrC2gaeidxE3zRvOQMDVNMzXN+67L+WiaBJwlTGM1S9NIcNPgu46ZBpENE8ShfI88aZhfhGns0jQS" +
            "wE0TD8I0FSLr2Rx0lujvNBvOEqbpMUrTSHDT0OQv+qTZDoQ0L8ppHPhFmKbeJE0jwU1jAWGaGZoI4yAmwh9dV1jK7cQBYRqvUZpGgpsGa2xmGh" +
            "9NhLsz2vvQNJP2LSwRTsRZwjQ2mdNIADcNpi35FjdEOjm92lOi5zQ4yeF0Ovj0v+/k9BjXVqwGBEQLJc+SC/CSvlZ+0lJZKXzdfyw77NabMsvF" +
            "llidCIjWBxMb+yLYusO2He6UYscWAqJlwcRGpMEEUYbvFyQ+a+qTYscWAqJqjIi9QO9upfZ4//SROSl2jCEgqj0mNpaC3Rnp/Sg27pRixxYCok" +
            "pjYuslnHI1rWDX1rF8KXZsAcVeT7fj5h0AoawQ6Q2/JdXncoraZ4LqDX9L8akHQXXT5BDxl7tKBlvLQyOljXuOjgbVE5+Cqv7nvMXCS/cqo8Lq" +
            "eZ04SSfe/6ohQux33GIESOzKriPXGHFp6PxsUJ2mJ0TiBEESH8+JrealxC6deORwGfnc8JhUV5KizBS/OudrKR64F1Rr+w96/Nefk8FWEsqb9a" +
            "n6FYvGA5hMnNi+jDhZJ75pKSPznT5GnJzqZwRIXNF4yDPw5TTBpZj/4VMNl/gVi5sBDAZOXG9aSpyiE9+tDJGHGw+Q6js5RdumchnxSboUL5qG" +
            "SFPXPg8uRUeyW+1s5MTOqFaM2LtsjVN1Ym9XQ4R4PMmt2oR4o5N1glgNeb/mRpYiUZDExXFi26KlYAOsnvwF7lRQuJQhAAA=" // bp4
           ,
            "H4sIAAAAAAAACmNiYGBghWIQ4AJibiibkeE/A8MCqDA3gyCQnvX//38Q/yD3UUaGZoYFDnf+z3dgPCC5jYFhi9N/KGCAgzwwyclA" +
            "GNSzQnAtENcBcTQLBMPE0fFQV+cwBxS+mBgE3gqThmkFQJENctNMDh0GhrtL/5k7ACOc0eLydsG727diRjZCExNMU4yUuONR+ykO" +
            "jAVp20GS+DQxA2lrjmJIsvr1X95xHcMHe5gmcBLihSiOZmlgANkAcppBKSLYRsHIAqBEA8xZkERzd2mdBRfDAwc+RkSiAZVlsERT" +
            "xzqaaEYBJNGA6jp4SQOqwLQ28zsyMJg4gxINB0gVNNH4sYwmmlEASTRsDEglzRwGB4dz/97bH8oxBVeE4BYTNNHUjpY0o4ABkmjY" +
            "GZBKGpCg3v/39u1H3beBEg0PSACaaOpHE80oYIAkGlANZMZhwgCvnv783+8Aq55Aivj4+fkgyonvX/mxjCw8FMAsaMfGlMOYAd7r" +
            "YTyxxhwkCesqoUf2KBiaYBa0QwKObFhvZTSyhyeYBW0TwiMb1GAEjZy85N+1bTSyhxeYBW3LwYtxkCD6iNdoZA8PAIpsUJv9Lrs2" +
            "JLLXfbvukFomYrPPdJqZrvtc08z1m51B4mvchR0L1bR3l6+TsHgr6rwt/elmZ1hDjZ0d0sCPZmEEt/phBvPBDFZb6O5wd+tOh9Rn" +
            "DjYyLu3Od9on2R1Yvdn5z8cA+5o5xxwOznTYdftRm3Pc7c3OIIO5oIawskIMrmNFNZgfZvCfJW4OMdfawAY3u7aDDQAZXNQTbM/2" +
            "twhosOcu34dtzh87JtmBDIZNBTAzQwyuRTNYADko3goGgIMC1FZ9ze1uBguKmlZv+8JlOrtB4hNjT5iBDOaBGsLICDG4HslgsAC4" +
            "DQcAuR7xcJ4YAAA=" // bp5
           ,
            "H4sIAAAAAAAACu1aXUxcRRQ+d/fCrlChBVGQFmhZME3BGJafjfzs0GtpLNWQaogv8iALAg2maJpYo5HWsmiMSvrGhrbUWHwoiYm3" +
            "LLCkCjZV429i7U+Cm2BjmxoVMJRWw8p1ztyZZdla0Acfup2TzN67c+/3zdk53/ydrAUA4nhBS+QFTQEDoJ9XJ0I+vfoMw8DvE4ln" +
            "FLAo/USFfqL0ZYwAnNxqcIOwPcc+74LVrUU1SystbbQ00uKhpZmWBnXpeay8R/qwf28uaL+l/rfyfxkGG33qtRcAqJBTzYK9p3kY" +
            "H94c7CWQRYCCxxfLGMhT6loNZKXXcvsLCjwDUJ1OW5s2ZtwXXi3yI2ANvnW3+XKL2gnYArr20N6lbpN2ZxmKho4kUzQ4F6Fo3qai" +
            "CeZnlaFomF64aFpVKRpppmhwreOiASaaJGXWjQ9RNEl4w0XTpkrRSDNFEw9cNHRNcyXAFIkUTTLecNE0qlI00kzR2CBiecKNUIqe" +
            "XA1QrKFo2Dabi2aXKkUjzRSNHSJmmp1AyOMw666v/74ERbMW3+Ki8ahSNNJM0eAZO3x6wkoUzdzCe0MomnVYwUXToErRSDNFkwAR" +
            "yxNWPkhPT3hF0aTgDRdNsypFI80UDW5bSu3FEN7TfGV8TMSeBl9KSk5OMl//9+m/XeqdVW4H8/G8W4ndCWxZKaBHZaUno2y6v9Yv" +
            "MnnRwZZ2e5qP58tYsEUyLTrXK4MdG+bjeS4ebDMJpnjil+XoZbBjw3w8P8WC3RT6yJUFU0QpetOV/6Ump/EYMx9PEbBgY/6gDwjB" +
            "NTvX6x6SwY4t8/GjfXiDhpVyzY5N8/EjeXiDhpUY7KtHj8lpPMYMg41/7AjatgAk/GWQzXR073deHs0M6Vp5vl55eEewFEf8F9tT" +
            "qzuubBk7csbuspTtLH32sq7hmS2XFpsh8jRKOGGDxPcIYrAASWPEZ0d3X52vcMzrWmbtviHcETLigc1j7x/Odg2GrvmRGKWVswJx" +
            "miD+ITFAfrJeJE0DRRVPXdK1b7sPVbV9oGu/h0bJr4sGmej1BNIMXXPOvFTuu6FreZzEsJt8Lepy4nsFMer+/PULpOlKakXSNxMl" +
            "nh5naSslxvpx9Li5cOzUbJZr8sOaYvSYp6/AZjP5WimxJYL4PkH883xX2OMDle1VDZO6hsRPL3Zxj9sClZ+dK38y7Y+HDerxJuFx" +
            "vEncFuVxuiB2vLudxPlHSVM9qVj/SLemvn6oavyErv05V+fu6fuUEhcHJi95NWwQPU7mJHFxJl9jlMcZgnjheA0ZPO8lTV5S8dq2" +
            "bkaAxO09T7iHQ89TYi3w2I9e7ShtEInXchKr1ST2RBHfL4hHDgbInsI61hVHTjs10RW/vBUg7QuGe6J3X+BayKntdrw49mhhZ2W2" +
            "6AqeFmyI6orMyOB5UupY8DBfdCrvAb8I3stdte6OgYIxrB8c+ZrJLYWTKJyvOcrj9YL4DTpA6KRI9jtvjPZfd2onqI5fqbEM4wAJ" +
            "HqTEVBVI/M7FdjZAcM3cgMS30DE++87mMNdUJFZcZ4fTh/St7Gcu/YVpWRYUgVkCqCpTJBGBfRkjVjjJgBs4WPkHYLYAnoZx9lOU" +
            "8Qz/5ztMYNYKwBwBxDFLWdiR/dy6bm01VzcK4AGFhIFrwATmrNDiJgH8BDrZtITAvGkvA25cAZgb2auixY6R1XvVEdmrDEjDsdcw" +
            "gbkrtJgX2aszhsE2wnPbzF513ALIvrAM3d9xKUzKGykAAA==" // bp6
           ,
            "H4sIAAAAAAAACu1aXUwcVRQ+A0N36VrWwtYWbGFbllZtxZ9dfiI/e7dTRWo0wAZiQrRG3dYaba2NPw/+gKVQE0NMH0zYgCVNqAab" +
            "aBwK7BAVrKJPffDBv0qlmPbFUG2MEisw3nN/loVa0Acfur1fctjZmTnfHO755sy9ZycFANKEIVzCEBrYAN1itws20s+obdv4fcT1" +
            "uQYnoZsQalpn9iBA31ZbAOLYw/6mw9KI6QAWtTC1emq1Hm4NwuqEJct5pBPH93JDTGb9N/u/gMnGmDqcWwB08IZ0TPZwdj8evDzZ" +
            "c04p0mmsZ7bkV/sIVUj14FJOqfSzzLlfAwMgdMnOC7XbvwSl03W4sYKfHNObAK+Aod3+3NywKVxbQNHQO4yLBmsRiuZCgmiYXoRo" +
            "LF2JRoGLBp91TDSR6Y9Lc2GcJIomAzeEaMK6Eo0CF80ySKg0+EzLNN0hgICBomEzJiGaWl2JRoGLxgEJlaYACME5zdmpW4pQNG48" +
            "S4imXleiUeCicULCRLh3U94Aiiaty8dEcz2eJURT51GiUeCiwTV2/PHUu+nIwKnZuTnNStwQomlQolEALprlIETzGgCRlQYPomgy" +
            "cUPOaZRoFICLBue6xc4AsErzA50I99mfEDkRxpMy3O4Mfvq/b//V6teWXQ2Iir5bkdMP8aac9szOATwoO3kLk61wdSIq+mUs2bKZ" +
            "ppKdnIiKPhdLNi5NT9k/Eu3xZaV4UCU7uRAVrYZ4smfsIFF3dnIiKloE8Wc2zupVspMTUbG0jz+zcd3Pf4xXyU42RMWSnCVbrtfV" +
            "nZ2cwGTjix1jjs0Ay2dsotFS3uy/GMuZNo01PrPijrLqEizvx6uyQvuObRkaqM4rHUr/omjXOdPANVs+NYct+zRavGGDxB5J3OWy" +
            "iFf/lkSO3Vn+4IRp7G47XPnk+6bx4V8xcpNtk5GOp62eWdOYeSRcFp0yjQJBYjs5X0yfT7xKEmMtypz6hkTOZ5WPfrCj//y5YPFu" +
            "Soz7ZcR7d2SXvvHQ0QBGLLpM4HBwPosSpyQQ3yCJfUerSKg/RiINpHzttjZjnEY8/J5p/PlbTfCJzlEa8V3W6YlW4+HTpoHE4maA" +
            "tDROHF5AvFoSv9RzDxn+upURH7i7jREg8d72cHD19LOUuNq6/2yrcebQ4UokdguS1FROXL+AeI0kfrHFIu7CGjbGXSf9jBjHeHO7" +
            "RQov2cGRjlet26b9hpazbWjS11SxQY6xaLLVeeaPcXbiGPdl1rAxxu7LaOCjIjnGYy33BfdtLBzC/cGCQ8UY8UpBogm+Bs/8iHMk" +
            "8YqXD8YjfrQ8YLwjVPHTUwfJKyzi560LqQHj4uynZbu8TRV5MuIUTly7IOIbJfF2qmMXLVzN/p9j3X/4jd7fTSPyQCXT8dsHaMQ7" +
            "b2UR1/W9fgIjxnmMFyO+go7XSuIUDUgjI/4u1pweMM5831tx8/5wCVZJNhRUbkj87p4JRoxldN0ixHjsK4ePl9kXbDuI7zzdm9lm" +
            "sH9z7hWmeV1QdMyVjqkaYRFhfZ60W5njOuGs/YNj3twVm7jjm9kljZPcMXcRR690xEGUV2w8YW5dKtT10vEzGI9f8THoY47eRa64" +
            "QTq2wDB3/PJ4iWs7d1y/iGN+YqhYzzDUtwaXDtWXGKp0nLK5Y/4iVyxIDHUVOtI8llXxUH1XcGRfWIfubx2b6+MbKQAA" // bp7
           ,
            "H4sIAAAAAAAACmNiYGBgBmJWBghgA2JuKJuR4T8DwwKoMDeDAJCe9f//fxD/IPdRRgYmxgUOIQwLHBjnSO5gYNji9B8KGOAgD0xy" +
            "MhAGISIQHArFwVCczQLBMPnhos5hDih8MTEIvBUmDdMKgCIb5KaZHDoMDHeX/jPXAUX2AcltIEnMyEZoYgLS1hzFjAyHgRokGBQc" +
            "3/1/bw/TxAFi8EIUh4o0MDBBfW5QigiBUTCyACjRgEohcKIBpjQLOYYHDnyMH+yfJt8xBiUacBECTTQho4lmFDBAEg2wRIUkGlBd" +
            "BCqe2DbzOzIwmDiDEg07SBU00QSwjCaaUQBJNKC2DrykKWFwcPBj+ACvnrhADGiiCR4taUYBAyTRgBrG8DZN/e535n3ANs2/fHYz" +
            "UKIBt5ihiSabZTTRjAJIogHVQGYcJgzw6mnO//0OsOoJpIiPn58Popz4rlIAy8jCQwHMgnZsTDmMIZEN6vUwFqRtB0nCukrokT0K" +
            "hiaYBe2QgCMb1IbgAvZWGFPYLGC9ldHIHj5gFrRNCI/sI8AGI+MESfOXEX3bRiN7eIFZ0LYcOLJhDT30Ea/RyB4eABTZPED6Lrs2" +
            "pM4W+n7dIfWZsI24MZMZ78kLGzLXb3YGiV9xF3YsXKazW82E1eLfiVLT9KebnTmghrCzQxr4oSKM4FY/zGBemMHVLO4OMtt3OqSG" +
            "Odj8dWl3Pt4+ye7A6s3OLWxB9mfmHHM4ONNqV9WjNue425udQQbDWoCsrBCDQ9AM5oMZHMHs5nDoeptDapuDTYZbO9gAkMFvV4XY" +
            "6/0tAhrsvOvlgzbnfR2T7EAGc0ENYWaGGByMZjA/clD0CAWAgwLUVtUr/rQVFBSg/CDd5m0PCgpwG7YzDhwU8OkCRojB2SwIg8EC" +
            "4DYcAAVafNRpGAAA" // bp8
        };
    }
}
