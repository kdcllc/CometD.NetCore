Change Log
===============================================================================

Version 2.1.0 (unreleased)
---------------------------
* Add an xUnit test suite of 305 characterization tests
* Add a coverage gate: 80% line and 70% branch
* Replace AppVeyor with GitHub Actions CI, publishing to nuget.org with Trusted Publishing (OIDC)
* Set `VersionPrefix` to 2.1.0
* No library code changes

Version 2.0.7 (2021-04-06)
* update dependencies

Version 2.0.6 (2020-11-17)
---------------------------
* Removed several logging nuget packages are referenced, but are unused #16
* Honor the timeout advice given by the server #13
* Update StateUpdateInProgressMutex to use lock #14

Version 2.0.5 (2020-05-03)
---------------------------
* Fix issue with the locking on the exceptions

Version 2.0.0 (2019-02-20)
---------------------------
* Add support for `netcoreapp2.2` and `netcoreapp3.0`

Version 1.0.3 (2018-10-12)
----------------------------
 * Injecting debug logger instead of hard-coding it (Issue #1)

Version 1.0.2
----------------------------
 * Intial port of the library
