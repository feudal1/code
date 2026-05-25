#include "StdAfx.h"
#include "SDatabaseReactor.h"


#include "tchar.h"
//-----------------------------------------------------------------------------
CRX_IMPLEMENT_DYNAMIC(CSDatabaseReactor, CRxDbDatabaseReactor)

	//-----------------------------------------------------------------------------
	CSDatabaseReactor::CSDatabaseReactor (CRxDbDatabase *pDb) : CRxDbDatabaseReactor(), mpDatabase(pDb) {
		if ( pDb )
			pDb->addReactor (this) ;
}

//-----------------------------------------------------------------------------
CSDatabaseReactor::~CSDatabaseReactor () {
	Detach () ;
}

//-----------------------------------------------------------------------------
void CSDatabaseReactor::Attach (CRxDbDatabase *pDb) {
	Detach () ;
	if ( mpDatabase == NULL ) {
		if ( (mpDatabase =pDb) != NULL )
			pDb->addReactor (this) ;
	}
}

void CSDatabaseReactor::Detach () {
	if ( mpDatabase ) {
		mpDatabase->removeReactor (this) ;
		mpDatabase =NULL ;
	}
}

CRxDbDatabase *CSDatabaseReactor::Subject () const {
	return (mpDatabase) ;
}

bool CSDatabaseReactor::IsAttached () const {
	return (mpDatabase != NULL) ;
}

// -----------------------------------------------------------------------------
void CSDatabaseReactor::objectAppended(const CRxDbDatabase * dwg, const CRxDbObject * dbObj)
{

	//如果是圆，改变圆的颜色为红色
	if(dbObj->isKindOf (CRxDbCircle::desc ()) )
	{
		CRxDbCircle* pCir = CRxDbCircle::cast(dbObj);
		//升级打开模式,修改对象

		pCir->upgradeOpen ();
		pCir->setColorIndex (1);
		crxutPrintf(_T("\n创建了圆\n"));

	}
	else if(dbObj->isKindOf (CRxDbLine::desc ()))
	{ 
		//如果是直线，改变颜色为黄色
		CRxDbLine * pLine= CRxDbLine::cast(dbObj);
		//升级打开模式,修改对象
		pLine->upgradeOpen ();
		pLine->setColorIndex (2);
		crxutPrintf(_T("\n创建了直线\n"));

	}

}

// -----------------------------------------------------------------------------
void CSDatabaseReactor::objectModified(const CRxDbDatabase * dwg, const CRxDbObject * dbObj)
{
	CRxDbDatabaseReactor::objectModified (dwg, dbObj) ;
}

// -----------------------------------------------------------------------------
void CSDatabaseReactor::objectErased(const CRxDbDatabase * dwg, const CRxDbObject * dbObj, CAXA::Boolean pErased)
{
	CRxDbDatabaseReactor::objectErased (dwg, dbObj, pErased) ;
}

// -----------------------------------------------------------------------------
void CSDatabaseReactor::objectOpenedForModify(const CRxDbDatabase * dwg, const CRxDbObject * dbObj)
{
	CRxDbDatabaseReactor::objectOpenedForModify (dwg, dbObj) ;
}

// -----------------------------------------------------------------------------
void CSDatabaseReactor::headerSysVarWillChange(const CRxDbDatabase * dwg, const CxCHAR * name)
{
	CRxDbDatabaseReactor::headerSysVarWillChange (dwg, name) ;
}

// -----------------------------------------------------------------------------
void CSDatabaseReactor::headerSysVarChanged(const CRxDbDatabase * dwg, const CxCHAR * name, CAXA::Boolean bSuccess)
{
	CRxDbDatabaseReactor::headerSysVarChanged (dwg, name, bSuccess) ;
}

// -----------------------------------------------------------------------------
void CSDatabaseReactor::objectReAppended(const CRxDbDatabase * dwg, const CRxDbObject * dbObj)
{
	CRxDbDatabaseReactor::objectReAppended (dwg, dbObj) ;



}

// -----------------------------------------------------------------------------
void CSDatabaseReactor::objectUnAppended(const CRxDbDatabase * dwg, const CRxDbObject * dbObj)
{
	CRxDbDatabaseReactor::objectUnAppended (dwg, dbObj) ;
}
