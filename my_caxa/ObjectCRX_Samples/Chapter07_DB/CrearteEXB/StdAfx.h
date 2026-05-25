//-----------------------------------------------------------------------------
//- StdAfx.h : include file for standard system include files,
//-      or project specific include files that are used frequently,
//-      but are changed infrequently
//-----------------------------------------------------------------------------
#pragma once

#pragma pack (push, 8)
#pragma warning(disable: 4786 4996)
//#pragma warning(disable: 4098)

//-----------------------------------------------------------------------------
#define STRICT

#ifndef VC_EXTRALEAN
#define VC_EXTRALEAN			//- Exclude rarely-used stuff from Windows headers
#endif

//- Modify the following defines if you have to target a platform prior to the ones specified below.
//- Refer to MSDN for the latest info on corresponding values for different platforms.
#ifndef WINVER				// Allow use of features specific to Windows XP or later.
#define WINVER 0x0501		// Change this to the appropriate value to target Windows 98 and Windows 2000 or later.
#endif

#ifndef _WIN32_WINNT		// Allow use of features specific to Windows XP or later.
#define _WIN32_WINNT 0x0501	// Change this to the appropriate value to target Windows 2000 or later.
#endif						

#ifndef _WIN32_WINDOWS		// Allow use of features specific to Windows 98 or later.
#define _WIN32_WINDOWS 0x0410 // Change this to the appropriate value to target Windows Me or later.
#endif

#ifndef _WIN32_IE			// Allow use of features specific to IE 6.0 or later.
#define _WIN32_IE 0x0600	// Change this to the appropriate value to target IE 6.0 or later.
#endif



//- ObjectARX and OMF headers needs this
#include <map>


//-----------------------------------------------------------------------------
#include <afxwin.h>				//- MFC core and standard components
#include <afxext.h>				//- MFC extensions

#ifndef _AFX_NO_OLE_SUPPORT
#include <afxole.h>				//- MFC OLE classes
#include <afxodlgs.h>			//- MFC OLE dialog classes
#include <afxdisp.h>			//- MFC Automation classes
#endif // _AFX_NO_OLE_SUPPORT

#ifndef _AFX_NO_DB_SUPPORT
#include <afxdb.h>				//- MFC ODBC database classes
#endif // _AFX_NO_DB_SUPPORT

#ifndef _AFX_NO_DAO_SUPPORT
#include <afxdao.h>				//- MFC DAO database classes
#endif // _AFX_NO_DAO_SUPPORT

#include <afxdtctl.h>			//- MFC support for Internet Explorer 4 Common Controls
#ifndef _AFX_NO_AFXCMN_SUPPORT
#include <afxcmn.h>				//- MFC support for Windows Common Controls
#endif // _AFX_NO_AFXCMN_SUPPORT



//CAXA Include
//#include "crxHeaders.h"

#pragma comment (lib ,"Crx.lib")
#pragma comment (lib ,"CrxDb.lib")
#pragma comment (lib ,"CrxEdApi.lib")
#pragma comment (lib ,"CrxGe.lib")
#pragma comment (lib ,"CrxGi.lib")
#include "CRxDefine.h"

//----- CAXA editor API
#include "rxdict.h"
#include "crxcmd.h"
#include "crxEntryPoint.h"

#include "CRxExtensionModule.h"

//对象头文件
#include "dbents.h"

//CRxDbHostApplicationServices()所在头文件
#include "dbapserv.h"
#include "dbpl.h"
#include "gearc2d.h"
#include "gept2dar.h"
#include "gept3dar.h"

#include"gemat3d.h"
#include "dbelipse.h"
#include "dbspline.h "
#include "dbmtext.h"
#include "crxChar.h "
#include "dbhatch.h"

#include "crxedcds.h"
#include "cdscodes.h"

#include "dbdim.h"
#include "geassign.h"
#include "geassign.h"

#include "crxutcds.h"

#include "crxed.h"
#include "dbmain.h"

#include "rxmfcapi.h"
//#include "dbspfilt.h"
//#include "dblyfilt.h"

#pragma pack (pop)

