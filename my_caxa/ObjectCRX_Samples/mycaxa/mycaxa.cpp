// mycaxa.cpp : Initialization functions

#include "StdAfx.h"
#include "resource.h"
#include <afxdllx.h>

AC_IMPLEMENT_EXTENSION_MODULE(MyCaxaDLL)

#ifdef NEVER
AFX_EXTENSION_MODULE MyCaxaExtDLL = { NULL, NULL };
#endif

extern "C"
BOOL WINAPI DllMain(HINSTANCE hInstance, DWORD dwReason, LPVOID lpReserved)
{
	UNREFERENCED_PARAMETER(lpReserved);

	if (dwReason == DLL_PROCESS_ATTACH)
	{
		_hdllInstance = hInstance;
		MyCaxaDLL.AttachInstance(hInstance);
	}
	else if (dwReason == DLL_PROCESS_DETACH)
	{
		MyCaxaDLL.DetachInstance();
	}
	return TRUE;
}
